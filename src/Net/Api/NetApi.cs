using System;
using System.Collections.Generic;

namespace ClimbTogether.Networking
{
    public interface INetMessage
    {
        void Write(BitWriter w);
        void Read(BitReader r);
    }

    [AttributeUsage(AttributeTargets.Struct | AttributeTargets.Class, Inherited = false)]
    public sealed class NetMessageAttribute : Attribute
    {
        public ushort Id { get; }
        public bool HostOnly { get; set; }
        public int RateLimit { get; set; }
        public NetMessageAttribute(ushort id) { Id = id; }
    }

    public enum Delivery : byte
    {
        Reliable = 0,
        Unreliable = 1,
    }

    public enum TargetKind : byte { All, Others, Host, Peer, AllExcept }

    public readonly struct Target
    {
        public readonly TargetKind Kind;
        public readonly byte Peer;
        private Target(TargetKind k, byte p) { Kind = k; Peer = p; }

        public static Target All => new Target(TargetKind.All, 0);
        public static Target Others => new Target(TargetKind.Others, 0);
        public static Target Host => new Target(TargetKind.Host, 0);
        public static Target ToPeer(byte peer) => new Target(TargetKind.Peer, peer);
        public static Target AllExcept(byte peer) => new Target(TargetKind.AllExcept, peer);
        public override string ToString() => Kind == TargetKind.Peer || Kind == TargetKind.AllExcept ? Kind + ":" + Peer : Kind.ToString();
    }

    public readonly struct MessageContext
    {
        public readonly byte Sender;
        public readonly double SentTime;
        public readonly Delivery Delivery;
        public MessageContext(byte sender, double sentTime, Delivery delivery) { Sender = sender; SentTime = sentTime; Delivery = delivery; }
        public bool FromHost => Sender == NetConst.HostPeer;
        public bool IsLocal => Sender == Net.LocalPeer;
    }

    public static class NetConst
    {
        public const byte HostPeer = 0;
        public const byte InvalidPeer = 255;
        public const int MaxPlayers = 4;
        public const byte ProtocolVersion = 16;
        public const ushort Magic = 0xC17B;
        public const int TickRate = 30;
        public const int MaxUnreliablePayload = 1100;
    }

    public sealed class NetPeerInfo
    {
        public byte Id;
        public string Name;
        public ulong SteamId;
        public float RttMs;
        public float Loss;
        public bool IsLocal;
        public bool IsHost => Id == NetConst.HostPeer;
        public bool InGame;
        public override string ToString() => $"#{Id} {Name}";
    }

    public interface INetBackend
    {
        bool Active { get; }
        bool IsHost { get; }
        byte LocalPeer { get; }
        double Time { get; }
        IReadOnlyList<NetPeerInfo> Peers { get; }
        void Send<T>(in T msg, Target target, Delivery delivery) where T : struct, INetMessage;
        void Subscribe<T>(Action<T, MessageContext> handler) where T : struct, INetMessage;
        void Unsubscribe<T>(Action<T, MessageContext> handler) where T : struct, INetMessage;
        void Kick(byte peer, string reason);
    }

    public static class Net
    {
        private static INetBackend _backend;
        [ThreadStatic] private static int _suppress;

        public static INetBackend Backend { get => _backend; set => _backend = value; }

        public static bool Active => _backend != null && _backend.Active;
        public static bool IsHost => Active && _backend.IsHost;
        public static bool IsClient => Active && !_backend.IsHost;
        public static bool IsAuthority => !Active || _backend.IsHost;
        public static byte LocalPeer => _backend != null && _backend.Active ? _backend.LocalPeer : NetConst.HostPeer;
        public static double Time => _backend != null && _backend.Active ? _backend.Time : UnityTimeFallback();
        public static IReadOnlyList<NetPeerInfo> Peers => _backend != null ? _backend.Peers : Array.Empty<NetPeerInfo>();
        public static int PlayerCount => Active ? _backend.Peers.Count : 1;

        public static NetPeerInfo GetPeer(byte id)
        {
            var ps = Peers;
            for (int i = 0; i < ps.Count; i++) if (ps[i].Id == id) return ps[i];
            return null;
        }

        public static void Send<T>(in T msg, Target target, Delivery delivery = Delivery.Reliable) where T : struct, INetMessage
        {
            if (!Active) return;
            _backend.Send(in msg, target, delivery);
        }

        public static void On<T>(Action<T, MessageContext> handler) where T : struct, INetMessage => MessageBus.Subscribe(handler);
        public static void Off<T>(Action<T, MessageContext> handler) where T : struct, INetMessage => MessageBus.Unsubscribe(handler);

        public static bool Suppressed => _suppress > 0;

        public static SuppressScope Suppress() { _suppress++; return default; }

        public readonly struct SuppressScope : IDisposable { public void Dispose() { _suppress--; } }

        public static void Kick(byte peer, string reason) { if (IsHost) _backend.Kick(peer, reason); }

        public static event Action SessionStarted;
        public static event Action<string> SessionEnded;
        public static event Action<NetPeerInfo> PeerJoined;
        public static event Action<NetPeerInfo> PeerLeft;

        public static void RaiseSessionStarted() => SafeInvoke(SessionStarted, "SessionStarted");
        public static void RaiseSessionEnded(string reason) { try { SessionEnded?.Invoke(reason); } catch (Exception e) { CtLog.Error("SessionEnded handler", e); } }
        public static void RaisePeerJoined(NetPeerInfo p) { try { PeerJoined?.Invoke(p); } catch (Exception e) { CtLog.Error("PeerJoined handler", e); } }
        public static void RaisePeerLeft(NetPeerInfo p) { try { PeerLeft?.Invoke(p); } catch (Exception e) { CtLog.Error("PeerLeft handler", e); } }

        private static void SafeInvoke(Action a, string name) { try { a?.Invoke(); } catch (Exception e) { CtLog.Error(name + " handler", e); } }

        public static Func<double> UnityTimeFallback = () => System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;
    }

    public static class MessageBus
    {
        private static readonly Dictionary<Type, Delegate> _handlers = new Dictionary<Type, Delegate>();

        public static void Subscribe<T>(Action<T, MessageContext> h) where T : struct, INetMessage
        {
            MessageRegistry.Ensure<T>();
            _handlers[typeof(T)] = _handlers.TryGetValue(typeof(T), out var d) ? Delegate.Combine(d, h) : h;
        }

        public static void Unsubscribe<T>(Action<T, MessageContext> h) where T : struct, INetMessage
        {
            if (_handlers.TryGetValue(typeof(T), out var d))
            {
                var r = Delegate.Remove(d, h);
                if (r == null) _handlers.Remove(typeof(T)); else _handlers[typeof(T)] = r;
            }
        }

        public static void Dispatch<T>(in T msg, MessageContext ctx) where T : struct, INetMessage
        {
            if (!_handlers.TryGetValue(typeof(T), out var d)) return;
            foreach (var h in d.GetInvocationList())
            {
                try { ((Action<T, MessageContext>)h)(msg, ctx); }
                catch (Exception e) { CtLog.Error($"Handler for {typeof(T).Name} failed", e); }
            }
        }

        public static bool HasHandler(Type t) => _handlers.ContainsKey(t);
    }
}
