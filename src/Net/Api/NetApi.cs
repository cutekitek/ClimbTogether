using System;
using System.Collections.Generic;

namespace ClimbTogether.Networking
{
    /// <summary>A network message. Implement as a struct, annotate with <see cref="NetMessageAttribute"/>.</summary>
    public interface INetMessage
    {
        void Write(BitWriter w);
        void Read(BitReader r);
    }

    /// <summary>Binds a message struct to a wire id. Ids are allocated per module in <see cref="MsgIds"/>.</summary>
    [AttributeUsage(AttributeTargets.Struct | AttributeTargets.Class, Inherited = false)]
    public sealed class NetMessageAttribute : Attribute
    {
        public ushort Id { get; }
        /// <summary>Only the host may send this message (clients' copies are dropped at ingress).</summary>
        public bool HostOnly { get; set; }
        /// <summary>Max messages/second accepted per sending peer (0 = unlimited). Ingress rate limit.</summary>
        public int RateLimit { get; set; }
        public NetMessageAttribute(ushort id) { Id = id; }
    }

    public enum Delivery : byte
    {
        /// <summary>Reliable, ordered (per connection). Events, RPCs, spawns.</summary>
        Reliable = 0,
        /// <summary>Unreliable, unordered, may be dropped. Continuous state (poses, snapshots). Keep ≤ ~1100 bytes.</summary>
        Unreliable = 1,
    }

    public enum TargetKind : byte { All, Others, Host, Peer, AllExcept }

    /// <summary>Who receives a message. Client→client messages are relayed through the host (star topology).</summary>
    public readonly struct Target
    {
        public readonly TargetKind Kind;
        public readonly byte Peer;
        private Target(TargetKind k, byte p) { Kind = k; Peer = p; }

        /// <summary>Every peer including the sender (the sender's handler runs locally, synchronously).</summary>
        public static Target All => new Target(TargetKind.All, 0);
        /// <summary>Every peer except the sender.</summary>
        public static Target Others => new Target(TargetKind.Others, 0);
        public static Target Host => new Target(TargetKind.Host, 0);
        public static Target ToPeer(byte peer) => new Target(TargetKind.Peer, peer);
        /// <summary>Everyone (including sender) except <paramref name="peer"/>.</summary>
        public static Target AllExcept(byte peer) => new Target(TargetKind.AllExcept, peer);
        public override string ToString() => Kind == TargetKind.Peer || Kind == TargetKind.AllExcept ? Kind + ":" + Peer : Kind.ToString();
    }

    /// <summary>Metadata about a received message.</summary>
    public readonly struct MessageContext
    {
        /// <summary>Peer that originally sent the message (not the relaying host).</summary>
        public readonly byte Sender;
        /// <summary>Host session time (seconds) when the message was sent.</summary>
        public readonly double SentTime;
        public readonly Delivery Delivery;
        public MessageContext(byte sender, double sentTime, Delivery delivery) { Sender = sender; SentTime = sentTime; Delivery = delivery; }
        public bool FromHost => Sender == NetConst.HostPeer;
        /// <summary>True when the handler runs on the sending machine itself (Target.All / AllExcept loopback).</summary>
        public bool IsLocal => Sender == Net.LocalPeer;
    }

    public static class NetConst
    {
        public const byte HostPeer = 0;
        public const byte InvalidPeer = 255;
        /// <summary>Game rule: hard cap on players including the host.</summary>
        public const int MaxPlayers = 4;
        public const byte ProtocolVersion = 15; // 0.3.13: grab reach (PlayersBase+46), rides (InteractBase+14..17), door switch wait / lever permit (InteractBase+35..36), respawn method sync (EconomyBase+12), respawn-all target 254. 0.3.12: impact presses (InteractBase+13), rejoin records / restore, co-op saves and team disk lives (PlayersBase+44..45, WorldBase+25..27), per-player chamber level ids. 0.3.11: voice frame rx gain byte, economy state / team perks / computer respawn (EconomyBase+8..11). 0.3.10: denizen items bound to their item id, press/zone/lever/hold counts as world state (kinds 11-14). 0.3.9: roach kill/blast, mother anger, item drop layer (EntitiesBase+42..45). 0.3.8: player grabbing (PlayersBase+40..43), voice chat (UiBase+8..12). 0.3.7: pings, death notices, breakables, zone relay, glass hits, turret part state. 0.3.5: gamemode lobby, mass chase target, world FX replay, item inserts, mover phase. 0.3.4: entity aim segments, prop carry, chambers/bazaar, admin moves. 0.3.3: remote hand sprites (pose format, hand skin/anim msgs). 0.3.2: vent thing (host AI, victim msgs), lifts, group transit (Hadal Diver). 0.3.1: per-player artifact altar (0.3.0: mass state, turret state, vent thing, hatch world state, projectile steering)
        public const ushort Magic = 0xC17B;
        /// <summary>Network tick rate (Hz) for snapshots / pose sends.</summary>
        public const int TickRate = 30;
        public const int MaxUnreliablePayload = 1100;
    }

    public sealed class NetPeerInfo
    {
        public byte Id;
        public string Name;
        public ulong SteamId;
        /// <summary>Round-trip time in milliseconds (smoothed). 0 for the local peer.</summary>
        public float RttMs;
        /// <summary>Estimated packet loss 0..1.</summary>
        public float Loss;
        public bool IsLocal;
        public bool IsHost => Id == NetConst.HostPeer;
        /// <summary>Peer finished loading the world and is in game (set by the World module).</summary>
        public bool InGame;
        public override string ToString() => $"#{Id} {Name}";
    }

    /// <summary>
    /// Implemented by the session layer (Net/Session). The <see cref="Net"/> facade forwards to it.
    /// Kept as an interface so game modules compile and run (inactive) without a live session.
    /// </summary>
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

    /// <summary>
    /// Static entry point used by every game module.
    /// <code>
    /// Net.On&lt;MyMsg&gt;((m, ctx) =&gt; ...);           // in module Init
    /// if (Net.IsHost) Net.Send(new MyMsg{...}, Target.Others);
    /// </code>
    /// All handlers are invoked on the Unity main thread. When not in a session, <see cref="Active"/> is false,
    /// Send is a no-op and patches must fall through to vanilla behaviour.
    /// </summary>
    public static class Net
    {
        private static INetBackend _backend;
        [ThreadStatic] private static int _suppress;

        /// <summary>Installed by the session layer.</summary>
        public static INetBackend Backend { get => _backend; set => _backend = value; }

        /// <summary>True while connected to (or hosting) a multiplayer session.</summary>
        public static bool Active => _backend != null && _backend.Active;
        public static bool IsHost => Active && _backend.IsHost;
        public static bool IsClient => Active && !_backend.IsHost;
        /// <summary>True in single player OR when hosting: "this machine is authoritative for the world".</summary>
        public static bool IsAuthority => !Active || _backend.IsHost;
        public static byte LocalPeer => _backend != null && _backend.Active ? _backend.LocalPeer : NetConst.HostPeer;
        /// <summary>Synchronized host session time in seconds (monotonic). Falls back to realtime when inactive.</summary>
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

        /// <summary>Register a handler. Safe to call before a session exists (handlers persist across sessions).</summary>
        public static void On<T>(Action<T, MessageContext> handler) where T : struct, INetMessage => MessageBus.Subscribe(handler);
        public static void Off<T>(Action<T, MessageContext> handler) where T : struct, INetMessage => MessageBus.Unsubscribe(handler);

        /// <summary>
        /// True while applying a remote change. Patches that broadcast local actions must check this to avoid echo:
        /// <code>if (Net.Suppressed) return;</code>
        /// </summary>
        public static bool Suppressed => _suppress > 0;

        /// <summary><code>using (Net.Suppress()) { apply remote change via game API }</code></summary>
        public static SuppressScope Suppress() { _suppress++; return default; }

        public readonly struct SuppressScope : IDisposable { public void Dispose() { _suppress--; } }

        public static void Kick(byte peer, string reason) { if (IsHost) _backend.Kick(peer, reason); }

        /// <summary>Lifecycle events raised by the session layer (main thread).</summary>
        public static event Action SessionStarted;
        public static event Action<string> SessionEnded;
        public static event Action<NetPeerInfo> PeerJoined;
        public static event Action<NetPeerInfo> PeerLeft;

        public static void RaiseSessionStarted() => SafeInvoke(SessionStarted, "SessionStarted");
        public static void RaiseSessionEnded(string reason) { try { SessionEnded?.Invoke(reason); } catch (Exception e) { CtLog.Error("SessionEnded handler", e); } }
        public static void RaisePeerJoined(NetPeerInfo p) { try { PeerJoined?.Invoke(p); } catch (Exception e) { CtLog.Error("PeerJoined handler", e); } }
        public static void RaisePeerLeft(NetPeerInfo p) { try { PeerLeft?.Invoke(p); } catch (Exception e) { CtLog.Error("PeerLeft handler", e); } }

        private static void SafeInvoke(Action a, string name) { try { a?.Invoke(); } catch (Exception e) { CtLog.Error(name + " handler", e); } }

        /// <summary>Set by the plugin to Unity's realtimeSinceStartupAsDouble (keeps this file Unity-free).</summary>
        public static Func<double> UnityTimeFallback = () => System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;
    }

    /// <summary>
    /// Type-keyed handler registry shared by all backends. The session layer calls <see cref="Dispatch"/> after
    /// decoding; it also uses <see cref="MessageRegistry"/> to map ids to types.
    /// </summary>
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
