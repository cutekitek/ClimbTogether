using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using ClimbTogether.Networking;
using ClimbTogether.Networking.Session;
using ClimbTogether.Networking.Transport;

namespace ClimbTogether.Tests
{
    public static class TransportTests
    {
        private static bool Pump(Func<bool> cond, int timeoutMs, params ITransport[] ts)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                foreach (var t in ts) t.Poll();
                if (cond()) return true;
                Thread.Sleep(2);
            }
            return cond();
        }

        [Test]
        public static void DelayLineOrdersReliableAndDropsUnreliable()
        {
            var sim = new NetworkSimulation { LatencyMs = 50, JitterMs = 45, LossPercent = 30 };
            var line = new DelayLine<int>(7);
            int dropped = 0;
            for (int i = 0; i < 1000; i++) if (!line.Enqueue(i, reliable: i % 2 == 0, now: i * 0.001, sim)) dropped++;
            Assert.True(dropped > 80 && dropped < 220, "unreliable loss ≈ 30% of 500: " + dropped);
            Assert.True(!line.TryDequeue(0.0, out _), "nothing before latency");
            var got = new List<int>();
            while (line.TryDequeue(100.0, out int v)) got.Add(v);
            var reliable = got.Where(v => v % 2 == 0).ToList();
            Assert.Equal(500, reliable.Count, "no reliable item lost");
            Assert.True(reliable.SequenceEqual(Enumerable.Range(0, 500).Select(i => i * 2)), "reliable in order");
        }

        [Test]
        public static void LoopbackConnectSendDisconnect()
        {
            double now = 0;
            var net = new LoopbackNetwork(() => now);
            var server = new LoopbackTransport(net, "srv");
            var client = new LoopbackTransport(net, "x", new NetworkSimulation { LatencyMs = 10 });
            var serverEvents = new List<string>();
            var clientEvents = new List<string>();
            server.Connected += c => serverEvents.Add("c" + c);
            server.DataReceived += (c, d) => serverEvents.Add("d" + d.Count);
            server.Disconnected += (c, r) => serverEvents.Add("x" + r);
            client.Connected += c => clientEvents.Add("c" + c);
            client.Disconnected += (c, r) => clientEvents.Add("x" + r);
            server.StartServer(1);
            client.Connect("srv");
            client.Send(1, new ArraySegment<byte>(new byte[] { 1, 2, 3 }), true);
            now += 0.005; server.Poll();
            Assert.Equal(0, serverEvents.Count, "latency respected");
            now += 0.01; server.Poll(); client.Poll();
            Assert.True(serverEvents.SequenceEqual(new[] { "c1", "d3" }), string.Join(",", serverEvents));
            Assert.True(clientEvents.SequenceEqual(new[] { "c1" }), "client connected");

            var third = new LoopbackTransport(net, "y");
            var thirdEvents = new List<string>();
            third.Disconnected += (c, r) => thirdEvents.Add(r);
            third.Connect("srv");
            third.Poll();
            Assert.True(thirdEvents.SequenceEqual(new[] { "Server full" }), "transport cap");

            server.Disconnect(1, "bye");
            now += 0.1; client.Poll();
            Assert.True(clientEvents.Last() == "xbye", "remote disconnect reason");
            server.Shutdown();
        }

        [Test]
        public static void LocalTransportTcpAndUdpOverLocalhost()
        {
            var server = new LocalTransport(0, bindAddress: "127.0.0.1");
            var client = new LocalTransport(0);
            try
            {
                int serverConn = -1, clientConn = -1;
                var sRecv = new List<(byte[] d, bool big)>();
                var cRecv = new List<byte[]>();
                string clientDisc = null;
                server.Connected += c => serverConn = c;
                server.DataReceived += (c, d) => sRecv.Add((d.ToArray(), d.Count > 1000));
                client.Connected += c => clientConn = c;
                client.DataReceived += (c, d) => cRecv.Add(d.ToArray());
                client.Disconnected += (c, r) => clientDisc = r;

                server.StartServer(3);
                Assert.True(server.Port > 0, "bound");
                Assert.Equal("127.0.0.1:" + server.Port, server.JoinCode);
                client.Connect("127.0.0.1:" + server.Port);
                Assert.True(Pump(() => serverConn > 0 && clientConn > 0, 5000, server, client), "connected");

                // Large reliable both ways (≥ 256 KB) + ordering with small frames around it.
                var big = new byte[300 * 1024];
                new Random(1).NextBytes(big);
                client.Send(clientConn, new ArraySegment<byte>(new byte[] { 1 }), true);
                client.Send(clientConn, new ArraySegment<byte>(big), true);
                client.Send(clientConn, new ArraySegment<byte>(new byte[] { 2 }), true);
                server.Send(serverConn, new ArraySegment<byte>(big, 1, big.Length - 1), true);
                Assert.True(Pump(() => sRecv.Count >= 3 && cRecv.Count >= 1, 5000, server, client), "big messages arrived");
                Assert.True(sRecv[0].d.SequenceEqual(new byte[] { 1 }) && sRecv[1].d.SequenceEqual(big) && sRecv[2].d.SequenceEqual(new byte[] { 2 }), "reliable order + content");
                Assert.True(cRecv[0].SequenceEqual(big.Skip(1)), "server→client big content");

                // Unreliable over UDP once the endpoint is bound (retry: the very first ones may go before binding).
                sRecv.Clear(); cRecv.Clear();
                bool udpOk = Pump(() =>
                {
                    client.Send(clientConn, new ArraySegment<byte>(new byte[] { 9, 9 }), false);
                    server.Send(serverConn, new ArraySegment<byte>(new byte[] { 8 }), false);
                    return sRecv.Any(x => x.d.Length == 2) && cRecv.Any(x => x.Length == 1);
                }, 5000, server, client);
                Assert.True(udpOk, "unreliable datagrams flow both ways");

                server.Disconnect(serverConn, "kicked for test");
                Assert.True(Pump(() => clientDisc != null, 5000, client), "client sees disconnect");
                Assert.Equal("kicked for test", clientDisc);
            }
            finally
            {
                client.Shutdown();
                server.Shutdown();
            }
        }

        [Test]
        public static void LocalTransportConnectFailureIsReported()
        {
            var probe = new LocalTransport(0, bindAddress: "127.0.0.1");
            probe.StartServer(1);
            int port = probe.Port;
            probe.Shutdown(); // nothing listens there now
            var client = new LocalTransport(0);
            string reason = null;
            client.Disconnected += (c, r) => reason = r;
            try
            {
                client.Connect("127.0.0.1:" + port);
                Assert.True(Pump(() => reason != null, 8000, client), "failure reported");
                Assert.True(reason.Contains("Could not connect"), reason);
            }
            finally { client.Shutdown(); }
        }

        [Test]
        public static void SessionOverLocalTransportWithLargeBlob()
        {
            NetSession.SwapBackendDuringDispatch = true;
            int port = 0;
            LocalTransport hostTransport = null;
            var hostOpt = new SessionOptions
            {
                TransportFactory = () => hostTransport = new LocalTransport(0, bindAddress: "127.0.0.1"),
                LocalName = () => "H", GameMvid = "m", ModVersion = "1", PublishStats = false,
            };
            var clientOpt = new SessionOptions
            {
                TransportFactory = () => new LocalTransport(0, new NetworkSimulation { LatencyMs = 20, JitterMs = 10, LossPercent = 10 }),
                LocalName = () => "C", GameMvid = "m", ModVersion = "1", PublishStats = false,
            };
            var host = new NetSession(hostOpt);
            var client = new NetSession(clientOpt);
            var rec = new Recorder<TBlob>();
            var seq = new Recorder<TSeq>();
            try
            {
                host.Host();
                port = hostTransport.Port;
                Assert.Equal("127.0.0.1:" + port, host.JoinCode);
                client.Join("127.0.0.1:" + port);
                var all = new[] { host, client };
                Func<Func<bool>, int, bool> run = (cond, ms) =>
                {
                    var sw = Stopwatch.StartNew();
                    while (sw.ElapsedMilliseconds < ms)
                    {
                        foreach (var s in all) s.Update();
                        foreach (var s in all) s.Flush();
                        if (cond()) return true;
                        Thread.Sleep(2);
                    }
                    return cond();
                };
                Assert.True(run(() => client.State == SessionState.Connected, 5000), "joined over TCP: " + client.LastError);

                var data = new byte[512 * 1024];
                new Random(5).NextBytes(data);
                host.Send(new TBlob { Data = data }, Target.Others, Delivery.Reliable);
                for (int i = 0; i < 100; i++) client.Send(new TSeq { N = i }, Target.Host, Delivery.Reliable);
                Assert.True(run(() => rec.For(client).Count == 1 && seq.For(host).Count == 100, 8000), "blob + reliable stream delivered");
                Assert.True(rec.For(client)[0].Msg.Data.SequenceEqual(data), "blob intact");
                Assert.True(seq.For(host).Select(x => x.Msg.N).SequenceEqual(Enumerable.Range(0, 100)), "ordered");

                Assert.True(run(() => client.Clock.SampleCount >= 3, 5000), "pings answered over UDP/TCP");
                Assert.True(Math.Abs(client.Time - host.Time) < 0.05, $"clock close: {client.Time - host.Time}");

                client.Leave();
                Assert.True(run(() => host.Peers.Count == 1, 5000), "host saw the leave");
            }
            finally
            {
                rec.Dispose(); seq.Dispose();
                client.Leave(); host.Leave();
                Net.Backend = null;
            }
        }
    }
}
