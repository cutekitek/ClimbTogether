using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using ClimbTogether.Networking.Session;
using ClimbTogether.Networking.Transport;

namespace ClimbTogether.Tests
{
    [NetMessage(MsgIds.ExternalBase + 900)]
    public struct TChat : INetMessage
    {
        public int Value;
        public string Text;
        public void Write(BitWriter w) { w.WriteInt(Value); w.WriteString(Text); }
        public void Read(BitReader r) { Value = r.ReadInt(); Text = r.ReadString(); }
    }

    [NetMessage(MsgIds.ExternalBase + 901, RateLimit = 5)]
    public struct TRate : INetMessage
    {
        public int V;
        public void Write(BitWriter w) => w.WriteVarInt(V);
        public void Read(BitReader r) => V = r.ReadVarInt();
    }

    [NetMessage(MsgIds.ExternalBase + 902, HostOnly = true)]
    public struct THostOnly : INetMessage
    {
        public int V;
        public void Write(BitWriter w) => w.WriteVarInt(V);
        public void Read(BitReader r) => V = r.ReadVarInt();
    }

    [NetMessage(MsgIds.ExternalBase + 903)]
    public struct TBlob : INetMessage
    {
        public byte[] Data;
        public void Write(BitWriter w) => w.WriteBlob(Data);
        public void Read(BitReader r) => Data = r.ReadBlob(8 * 1024 * 1024);
    }

    [NetMessage(MsgIds.ExternalBase + 904)]
    public struct TSeq : INetMessage
    {
        public int N;
        public void Write(BitWriter w) => w.WriteVarInt(N);
        public void Read(BitReader r) => N = r.ReadVarInt();
    }

    /// <summary>One received message as seen by a specific session.</summary>
    public struct Received<T>
    {
        public NetSession At;
        public T Msg;
        public MessageContext Ctx;
        public bool IsLocal;
    }

    /// <summary>Records every T dispatched to any session (MessageBus is process-global).</summary>
    public sealed class Recorder<T> : IDisposable where T : struct, INetMessage
    {
        public readonly List<Received<T>> All = new List<Received<T>>();
        private readonly Action<T, MessageContext> _h;

        public Recorder()
        {
            _h = (m, ctx) => All.Add(new Received<T> { At = Net.Backend as NetSession, Msg = m, Ctx = ctx, IsLocal = ctx.IsLocal });
            Net.On(_h);
        }

        public List<Received<T>> For(NetSession s) => All.FindAll(x => x.At == s);
        public void Clear() => All.Clear();
        public void Dispose() => Net.Off(_h);
    }

    /// <summary>Host + clients on a LoopbackNetwork driven by a manual clock.</summary>
    public sealed class SessionHarness : IDisposable
    {
        public double Now = 1000.0;
        public readonly LoopbackNetwork Network;
        public readonly List<NetSession> Sessions = new List<NetSession>();
        public readonly List<(NetSession s, string reason)> Ended = new List<(NetSession, string)>();
        public readonly List<(NetSession s, NetPeerInfo p)> Joined = new List<(NetSession, NetPeerInfo)>();
        public readonly List<(NetSession s, NetPeerInfo p)> Left = new List<(NetSession, NetPeerInfo)>();
        private readonly Action<string> _ended;
        private readonly Action<NetPeerInfo> _joined, _left;

        public SessionHarness()
        {
            NetSession.SwapBackendDuringDispatch = true;
            Network = new LoopbackNetwork(() => Now);
            _ended = r => Ended.Add((Net.Backend as NetSession, r));
            _joined = p => Joined.Add((Net.Backend as NetSession, p));
            _left = p => Left.Add((Net.Backend as NetSession, p));
            Net.SessionEnded += _ended;
            Net.PeerJoined += _joined;
            Net.PeerLeft += _left;
        }

        public NetSession Make(string name, NetworkSimulation sim = null, Action<SessionOptions> configure = null)
        {
            var o = new SessionOptions
            {
                TransportFactory = () => new LoopbackTransport(Network, "host", sim),
                TransportName = "Loopback",
                LocalName = () => name,
                Clock = () => Now,
                GameMvid = "mvid-test",
                ModVersion = "1.0.0",
                PublishStats = false,
                DefaultJoinAddress = () => "host",
            };
            configure?.Invoke(o);
            var s = new NetSession(o);
            Sessions.Add(s);
            return s;
        }

        public NetSession StartHost(NetworkSimulation sim = null)
        {
            var h = Make("Host", sim);
            h.Host();
            Assert.Equal(SessionState.Hosting, h.State, "host state");
            return h;
        }

        public NetSession JoinClient(string name, NetworkSimulation sim = null, bool expectSuccess = true)
        {
            var c = Make(name, sim);
            c.Join("host");
            bool ok = RunUntil(() => c.State == SessionState.Connected || c.State == SessionState.Offline, 10);
            if (expectSuccess) Assert.True(ok && c.State == SessionState.Connected, $"{name} failed to join: {c.LastError}");
            return c;
        }

        public void Step(int frames = 1, double dt = 1.0 / 60.0, IList<NetSession> only = null)
        {
            var list = only ?? Sessions;
            for (int i = 0; i < frames; i++)
            {
                Now += dt;
                foreach (var s in list) s.Update();
                foreach (var s in list) s.Flush();
            }
        }

        public bool RunUntil(Func<bool> cond, double maxSeconds, double dt = 1.0 / 60.0)
        {
            double end = Now + maxSeconds;
            while (Now < end)
            {
                if (cond()) return true;
                Step(1, dt);
            }
            return cond();
        }

        public void Dispose()
        {
            foreach (var s in Sessions) s.Leave();
            Net.SessionEnded -= _ended;
            Net.PeerJoined -= _joined;
            Net.PeerLeft -= _left;
            Net.Backend = null;
        }
    }
}
