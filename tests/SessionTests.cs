using System;
using System.Linq;
using ClimbTogether.Networking;
using ClimbTogether.Networking.Session;
using ClimbTogether.Networking.Transport;

namespace ClimbTogether.Tests
{
    public static class SessionTests
    {
        private static byte[] RawPacket(byte origin, TargetKind kind, byte targetPeer, ushort id, byte[] payload, bool reliable = true)
        {
            var w = new BitWriter();
            w.WriteUShort(NetConst.Magic); w.WriteByte(NetConst.ProtocolVersion); w.WriteByte(reliable ? (byte)1 : (byte)0);
            w.WriteVarUInt(0); w.WriteByte(origin); w.WriteByte((byte)kind); w.WriteByte(targetPeer); w.WriteVarUInt(0);
            w.WriteVarUInt(id + 1u); w.WriteVarUInt((uint)payload.Length); w.WriteBytes(payload, 0, payload.Length);
            return w.ToArray();
        }

        private static byte[] Encode<T>(T m) where T : struct, INetMessage { var w = new BitWriter(); m.Write(w); return w.ToArray(); }

        [Test]
        public static void HandshakeAssignsIdsAndRejectsFifthPlayer()
        {
            using (var h = new SessionHarness())
            {
                var host = h.StartHost();
                var c1 = h.JoinClient("Alice");
                var c2 = h.JoinClient("Bob");
                var c3 = h.JoinClient("Alice"); // duplicate name gets disambiguated
                h.Step(10);

                Assert.Equal(NetConst.HostPeer, host.LocalPeer);
                var ids = new[] { c1.LocalPeer, c2.LocalPeer, c3.LocalPeer }.OrderBy(x => x).ToArray();
                Assert.True(ids.SequenceEqual(new byte[] { 1, 2, 3 }), "client ids 1..3");
                foreach (var s in new[] { host, c1, c2, c3 })
                {
                    Assert.Equal(4, s.Peers.Count, "peer count");
                    Assert.Equal(1, s.Peers.Count(p => p.IsLocal), "exactly one local peer");
                    Assert.True(s.Peers.Single(p => p.IsLocal).Id == s.LocalPeer, "local peer id");
                }
                Assert.Equal("Alice (2)", host.Peers.Single(p => p.Id == c3.LocalPeer).Name);
                Assert.Equal("Bob", c1.Peers.Single(p => p.Id == c2.LocalPeer).Name);
                // PeerJoined: host sees 3, c1 sees host+2 later joiners = 3, c3 sees 3 existing peers.
                Assert.Equal(3, h.Joined.Count(j => j.s == host));
                Assert.Equal(3, h.Joined.Count(j => j.s == c1));
                Assert.Equal(3, h.Joined.Count(j => j.s == c3));
                Assert.True(!h.Joined.Any(j => j.p.IsLocal), "PeerJoined never for local peer");

                var c4 = h.JoinClient("Eve", expectSuccess: false);
                Assert.Equal(SessionState.Offline, c4.State);
                Assert.True(c4.LastError != null && c4.LastError.Contains("full"), "full reason: " + c4.LastError);
                h.Step(5);
                Assert.Equal(4, host.Peers.Count, "host still has 4 peers");
                Assert.True(!h.Ended.Any(e => e.s == c4), "no SessionEnded for a session that never started");

                // A slot frees up when someone leaves, and it can be reused.
                byte freed = c2.LocalPeer;
                c2.Leave();
                Assert.True(h.RunUntil(() => host.Peers.Count == 3 && c1.Peers.Count == 3, 2), "leave propagated");
                Assert.True(h.Left.Any(l => l.s == c1 && l.p.Name == "Bob"), "c1 got PeerLeft");
                var c5 = h.JoinClient("Dan");
                Assert.Equal(freed, c5.LocalPeer, "freed id reused");
                Assert.Equal(4, host.Peers.Count);
                Assert.True(h.Ended.Any(e => e.s == c2), "leaver got SessionEnded");
            }
        }

        [Test]
        public static void VersionMismatchesAreRejectedWithReadableReason()
        {
            using (var h = new SessionHarness())
            {
                h.StartHost();
                var badGame = h.Make("A", configure: o => o.GameMvid = "other-build");
                badGame.Join("host");
                h.RunUntil(() => badGame.State == SessionState.Offline, 5);
                Assert.True(badGame.LastError.Contains("White Knuckle version"), badGame.LastError);

                var badMod = h.Make("B", configure: o => o.ModVersion = "9.9.9");
                badMod.Join("host");
                h.RunUntil(() => badMod.State == SessionState.Offline, 5);
                Assert.True(badMod.LastError.Contains("9.9.9") && badMod.LastError.Contains("1.0.0"), badMod.LastError);

                var badSchema = h.Make("C", configure: o => o.SchemaHash = () => 0xDEADBEEF);
                badSchema.Join("host");
                h.RunUntil(() => badSchema.State == SessionState.Offline, 5);
                Assert.True(badSchema.LastError.Contains("schema"), badSchema.LastError);

                var nobody = h.Make("D");
                nobody.Join("nowhere");
                h.RunUntil(() => nobody.State == SessionState.Offline, 5);
                Assert.True(nobody.LastError.Contains("nowhere"), nobody.LastError);

                var refused = h.Make("E", configure: o => o.CanStart = () => "critical patches failed");
                refused.Join("host");
                Assert.Equal(SessionState.Offline, refused.State);
                Assert.Equal("critical patches failed", refused.LastError);
            }
        }

        [Test]
        public static void ReliableOrderingUnderLossAndLatency()
        {
            var sim = new NetworkSimulation { LatencyMs = 60, JitterMs = 40, LossPercent = 25 };
            using (var h = new SessionHarness())
            using (var rec = new Recorder<TSeq>())
            {
                var host = h.StartHost(sim);
                var c1 = h.JoinClient("A", sim);
                var c2 = h.JoinClient("B", sim);
                for (int i = 0; i < 300; i++)
                {
                    c1.Send(new TSeq { N = i }, Target.Others, Delivery.Reliable);
                    if (i % 7 == 0) h.Step(1);
                }
                Assert.True(h.RunUntil(() => rec.For(host).Count == 300 && rec.For(c2).Count == 300, 10), "all delivered");
                Assert.True(rec.For(host).Select(x => x.Msg.N).SequenceEqual(Enumerable.Range(0, 300)), "host order");
                Assert.True(rec.For(c2).Select(x => x.Msg.N).SequenceEqual(Enumerable.Range(0, 300)), "relayed order");
                Assert.Equal(0, rec.For(c1).Count, "Others excludes the sender");
            }
        }

        [Test]
        public static void UnreliableDeliveryAndLoss()
        {
            using (var h = new SessionHarness())
            using (var rec = new Recorder<TSeq>())
            {
                var host = h.StartHost();
                var c1 = h.JoinClient("A", new NetworkSimulation { LatencyMs = 30 });
                for (int i = 0; i < 50; i++) { c1.Send(new TSeq { N = i }, Target.Host, Delivery.Unreliable); h.Step(1); }
                h.Step(30);
                var got = rec.For(host);
                Assert.Equal(50, got.Count, "no loss configured → all unreliable messages arrive");
                Assert.True(got.All(x => x.Ctx.Delivery == Delivery.Unreliable && x.Ctx.Sender == c1.LocalPeer), "ctx");

                rec.Clear();
                var lossy = new NetworkSimulation { LossPercent = 50 };
                var c2 = h.JoinClient("B", lossy);
                for (int i = 0; i < 400; i++) { c2.Send(new TSeq { N = i }, Target.Host, Delivery.Unreliable); h.Step(1); }
                h.Step(10);
                int n = rec.For(host).Count;
                Assert.True(n > 100 && n < 300, "about half of the unreliable messages arrive: " + n);
                Assert.True(c2.State == SessionState.Connected, "pings survive loss");
            }
        }

        [Test]
        public static void RelayKeepsOriginalSenderAndTargets()
        {
            using (var h = new SessionHarness())
            using (var rec = new Recorder<TChat>())
            {
                var host = h.StartHost();
                var c1 = h.JoinClient("A"); var c2 = h.JoinClient("B"); var c3 = h.JoinClient("C");

                c1.Send(new TChat { Value = 1, Text = "dm" }, Target.ToPeer(c2.LocalPeer), Delivery.Reliable);
                h.Step(5);
                Assert.Equal(1, rec.All.Count, "only the target receives");
                Assert.True(rec.All[0].At == c2 && rec.All[0].Ctx.Sender == c1.LocalPeer && !rec.All[0].IsLocal, "relayed with original sender");

                rec.Clear();
                c1.Send(new TChat { Value = 2 }, Target.All, Delivery.Reliable);
                Assert.Equal(1, rec.All.Count, "All dispatches locally and synchronously");
                Assert.True(rec.All[0].At == c1 && rec.All[0].IsLocal && rec.All[0].Ctx.Sender == c1.LocalPeer, "local ctx");
                h.Step(5);
                Assert.Equal(4, rec.All.Count, "All reaches every peer exactly once");
                Assert.True(rec.All.Where(x => x.At != c1).All(x => x.Ctx.Sender == c1.LocalPeer && !x.IsLocal), "remote ctx");

                rec.Clear();
                c1.Send(new TChat { Value = 3 }, Target.AllExcept(c2.LocalPeer), Delivery.Unreliable);
                h.Step(5);
                Assert.True(rec.All.Select(x => x.At).OrderBy(s => s.LocalPeer).SequenceEqual(new[] { host, c1, c3 }), "AllExcept(c2)");

                rec.Clear();
                c2.Send(new TChat { Value = 4 }, Target.Host, Delivery.Reliable);
                h.Step(5);
                Assert.True(rec.All.Count == 1 && rec.All[0].At == host && rec.All[0].Ctx.Sender == c2.LocalPeer, "Host target");

                rec.Clear();
                host.Send(new TChat { Value = 5 }, Target.AllExcept(NetConst.HostPeer), Delivery.Reliable);
                Assert.Equal(0, rec.All.Count, "AllExcept(self) does not dispatch locally");
                h.Step(5);
                Assert.Equal(3, rec.All.Count);
                Assert.True(rec.All.All(x => x.Ctx.FromHost), "from host");

                rec.Clear();
                c3.Send(new TChat { Value = 6, Text = "x" }, Target.ToPeer(c3.LocalPeer), Delivery.Reliable);
                h.Step(3);
                Assert.True(rec.All.Count == 1 && rec.All[0].At == c3 && rec.All[0].IsLocal, "ToPeer(self) is local only");

                // Sent time is the sender's host-session time.
                rec.Clear();
                double t0 = host.Time;
                c1.Send(new TChat { Value = 7 }, Target.Others, Delivery.Reliable);
                h.Step(5);
                Assert.True(rec.All.All(x => Math.Abs(x.Ctx.SentTime - t0) < 0.1), "SentTime ≈ host time at send");
            }
        }

        [Test]
        public static void ClockSyncConvergesWithAsymmetricLatency()
        {
            using (var h = new SessionHarness())
            {
                // Client → host 100 ms, host → client 20 ms: the best possible estimate is off by (100-20)/2 = 40 ms.
                var host = h.StartHost(new NetworkSimulation { LatencyMs = 20, JitterMs = 5 });
                var c = h.JoinClient("A", new NetworkSimulation { LatencyMs = 100, JitterMs = 15 });
                double last = double.MinValue;
                for (int i = 0; i < 60 * 15; i++)
                {
                    h.Step(1);
                    double t = c.Time;
                    Assert.True(t >= last, "client time never goes backwards");
                    last = t;
                }
                double err = c.Time - host.Time;
                Assert.True(Math.Abs(err - 0.040) < 0.025, $"offset error {err * 1000:F1} ms (expected ≈ +40 ms)");
                Assert.True(Math.Abs(c.Clock.SmoothedRtt - 0.120) < 0.04, "rtt " + c.Clock.SmoothedRtt);
                var hostPeer = c.Peers.Single(p => p.IsHost);
                Assert.True(hostPeer.RttMs > 90 && hostPeer.RttMs < 170, "host peer rtt " + hostPeer.RttMs);
                Assert.True(host.Peers.Single(p => p.Id == c.LocalPeer).RttMs > 90, "host learns client rtt");
            }
        }

        [Test]
        public static void ClockSyncSlewsInsteadOfJumpingBack()
        {
            var cs = new ClockSync();
            cs.Init(hostTime: 100, localNow: 0);
            cs.AddSample(0, 100.05, 0.1); // offset 100.0
            double t1 = cs.Time(0.1);
            cs.AddSample(0.1, 99.0, 0.11); // claims host is ~1 s behind: must slew, not jump
            double last = t1;
            for (double now = 0.11; now < 3; now += 0.01)
            {
                cs.Update(now);
                double t = cs.Time(now);
                Assert.True(t >= last, "monotonic");
                Assert.True(t - last <= 0.0101, "never jumps forward when correcting backwards");
                last = t;
            }
            Assert.True(cs.Offset < 100.0 - 0.25, "slewed toward the new target: " + cs.Offset);
        }

        [Test]
        public static void RateLimitDropsExcess()
        {
            using (var h = new SessionHarness())
            using (var rec = new Recorder<TRate>())
            {
                var host = h.StartHost();
                var c = h.JoinClient("A");
                for (int i = 0; i < 20; i++) c.Send(new TRate { V = i }, Target.Host, Delivery.Reliable);
                h.Step(3);
                Assert.Equal(5, rec.For(host).Count, "burst capped at RateLimit");
                Assert.Equal(15L, host.Stats.DroppedRateLimited);
                h.Step(60); // one second refills the bucket
                for (int i = 0; i < 3; i++) c.Send(new TRate { V = i }, Target.Host, Delivery.Reliable);
                h.Step(3);
                Assert.Equal(8, rec.For(host).Count, "refilled");
                Assert.Equal(SessionState.Connected, c.State, "rate limiting does not kick");
            }
        }

        [Test]
        public static void IngressValidationAndMalformedKick()
        {
            using (var h = new SessionHarness())
            using (var chat = new Recorder<TChat>())
            using (var ho = new Recorder<THostOnly>())
            {
                var host = h.StartHost();
                var c1 = h.JoinClient("A");
                var c2 = h.JoinClient("B");
                const int conn = 1; // the client's loopback connection to the host
                byte me = c1.LocalPeer;
                ushort chatId = MessageRegistry.GetId<TChat>();

                // Spoofed sender: dropped, counted.
                c1.Transport.Send(conn, new ArraySegment<byte>(RawPacket(c2.LocalPeer, TargetKind.All, 0, chatId, Encode(new TChat { Value = 1 })) ), true);
                // HostOnly from a client: dropped at ingress (and refused by Send).
                c1.Transport.Send(conn, new ArraySegment<byte>(RawPacket(me, TargetKind.All, 0, MessageRegistry.GetId<THostOnly>(), Encode(new THostOnly { V = 1 }))), true);
                c1.Send(new THostOnly { V = 2 }, Target.All, Delivery.Reliable);
                // Unknown id: dropped.
                c1.Transport.Send(conn, new ArraySegment<byte>(RawPacket(me, TargetKind.All, 0, 60000, new byte[] { 1, 2, 3 })), true);
                h.Step(5);
                Assert.Equal(0, chat.All.Count, "spoofed message not delivered");
                Assert.Equal(0, ho.All.Count, "host-only message from client not delivered anywhere");
                Assert.Equal(1L, host.Stats.DroppedSpoofed);
                Assert.Equal(1L, host.Stats.DroppedHostOnly);
                Assert.Equal(1L, host.Stats.DroppedUnknown);
                Assert.Equal(SessionState.Connected, c1.State, "one spoof + drops are not enough for a kick");

                // A HostOnly message from the host is fine.
                host.Send(new THostOnly { V = 3 }, Target.Others, Delivery.Reliable);
                h.Step(5);
                Assert.Equal(2, ho.All.Count);

                // Malformed payloads (read past end) → kicked after the threshold.
                var bad = RawPacket(me, TargetKind.Host, 0, chatId, new byte[] { 7 });
                c1.Transport.Send(conn, new ArraySegment<byte>(bad), true);
                c1.Transport.Send(conn, new ArraySegment<byte>(bad), true);
                h.Step(10);
                Assert.True(c1.State == SessionState.Offline, "kicked after repeated malformed traffic");
                Assert.True(c1.LastError.Contains("malformed"), c1.LastError);
                Assert.Equal(2, host.Peers.Count, "host dropped the peer");
                Assert.True(h.Left.Any(l => l.s == c2 && l.p.Id == me), "other client told");
                Assert.Equal(SessionState.Connected, c2.State);

                // Garbage that is not even a packet counts as malformed too.
                c2.Transport.Send(conn, new ArraySegment<byte>(new byte[] { 1, 2, 3, 4, 5 }), false);
                h.Step(5);
                Assert.Equal(SessionState.Connected, c2.State, "single garbage packet tolerated");
            }
        }

        [Test]
        public static void KickTimeoutAndHostLeave()
        {
            using (var h = new SessionHarness())
            {
                var host = h.StartHost();
                var c1 = h.JoinClient("A"); var c2 = h.JoinClient("B"); var c3 = h.JoinClient("C");

                host.Kick(c1.LocalPeer, "go away");
                h.Step(5);
                Assert.Equal(SessionState.Offline, c1.State);
                Assert.Equal("go away", c1.LastError);
                Assert.True(h.Ended.Any(e => e.s == c1 && e.reason == "go away"), "kicked client SessionEnded");

                // c2 freezes (no Update/Flush): the host times it out, the frozen client times out the host too.
                h.Step(60 * 22, only: new[] { host, c3 });
                Assert.Equal(2, host.Peers.Count, "frozen client dropped");
                Assert.True(h.Left.Any(l => l.s == c3 && l.p.Name == "B"), "c3 told about B");

                host.Leave();
                Assert.Equal(SessionState.Offline, host.State);
                h.Step(5);
                Assert.Equal(SessionState.Offline, c3.State);
                Assert.True(c3.LastError.Contains("host left"), c3.LastError);
                Assert.True(h.Ended.Any(e => e.s == host), "host SessionEnded");
            }
        }

        [Test]
        public static void LargeReliableMessageIsRelayed()
        {
            using (var h = new SessionHarness())
            using (var rec = new Recorder<TBlob>())
            {
                h.StartHost(new NetworkSimulation { LatencyMs = 40, LossPercent = 10 });
                var c1 = h.JoinClient("A"); var c2 = h.JoinClient("B");
                var data = new byte[700 * 1024];
                new Random(3).NextBytes(data);
                c1.Send(new TBlob { Data = data }, Target.ToPeer(c2.LocalPeer), Delivery.Reliable);
                c1.Send(new TBlob { Data = new byte[] { 42 } }, Target.ToPeer(c2.LocalPeer), Delivery.Reliable);
                bool okd = h.RunUntil(() => rec.For(c2).Count == 2, 5);
                Assert.True(okd, $"delivered: c2={rec.For(c2).Count} all={rec.All.Count} hostmal={h.Sessions[0].Stats.Malformed} c2mal={c2.Stats.Malformed} st={c1.State},{c2.State}");
                Assert.True(rec.For(c2)[0].Msg.Data.SequenceEqual(data), "content intact");
                Assert.Equal((byte)42, rec.For(c2)[1].Msg.Data[0]);
            }
        }

        [Test]
        public static void StatsAndPublishing()
        {
            using (var h = new SessionHarness())
            using (var rec = new Recorder<TSeq>())
            {
                var host = h.Make("Host", configure: o => o.PublishStats = true);
                host.Host();
                Assert.True(NetStats.Current == host.Stats, "published");
                var c = h.JoinClient("A");
                for (int i = 0; i < 120; i++) { c.Send(new TSeq { N = i }, Target.Host, Delivery.Unreliable); h.Step(1); }
                h.Step(2);
                var t = host.Stats.GetMessageType(MessageRegistry.GetId<TSeq>());
                Assert.True(t != null && t.CountIn == 120 && t.CountInPerSec > 30, "per-type counters");
                var p = host.Stats.GetPeer(c.LocalPeer);
                Assert.True(p != null && p.BytesInPerSec > 0 && p.PacketsInPerSec > 30, "per-peer rates");
                Assert.True(host.Stats.Summary().Contains("#" + c.LocalPeer), host.Stats.Summary());
                Assert.True(c.Stats.GetPeer(NetConst.HostPeer).BytesOutPerSec > 0, "client out rate");
            }
        }

        [Test]
        public static void InactiveSessionIsInert()
        {
            var s = new NetSession(new SessionOptions { TransportFactory = () => throw new Exception("unused") });
            Assert.True(!s.Active && s.State == SessionState.Offline, "offline");
            s.Send(new TSeq { N = 1 }, Target.All, Delivery.Reliable); // no-op
            s.Update(); s.Flush(); s.Leave();
            s.Host(); // factory throws → readable error, still offline
            Assert.Equal(SessionState.Offline, s.State);
            Assert.True(s.LastError.Contains("unused"), s.LastError);
        }
    }
}
