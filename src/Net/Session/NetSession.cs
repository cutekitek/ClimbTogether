using System;
using System.Collections.Generic;
using ClimbTogether.Networking.Transport;

namespace ClimbTogether.Networking.Session
{
    /// <summary>
    /// The session layer: star topology over an <see cref="ITransport"/> (host = peer 0, clients 1..MaxPlayers-1).
    /// Implements <see cref="INetBackend"/> (the <see cref="Net"/> facade) and <see cref="ISessionControl"/> (UI).
    ///
    /// Driving it (main thread): <see cref="Update"/> once per frame (polls the transport, timers, clock slew),
    /// <see cref="Flush"/> once per frame after game code has queued its messages (sends the coalesced packets).
    ///
    /// Routing: a client sends everything to the host with the chosen <see cref="Target"/>; the host dispatches it
    /// locally if it is a recipient and relays it to every other recipient, keeping the original sender.
    /// <see cref="Target.All"/> / <see cref="Target.AllExcept"/> (and any target that includes the sender)
    /// also run the sender's own handlers synchronously inside <see cref="Send{T}"/>.
    ///
    /// Lifecycle events: host raises SessionStarted on Host(), then PeerJoined/PeerLeft for each client.
    /// A client raises SessionStarted after the Welcome, then PeerJoined for every peer already present
    /// (host included). PeerJoined/PeerLeft are never raised for the local peer. SessionEnded is raised after
    /// the session is torn down (Net.Active is already false), only if SessionStarted was raised.
    /// </summary>
    public sealed partial class NetSession : INetBackend, ISessionControl
    {
        private sealed class Remote
        {
            public int Conn;
            public NetPeerInfo Info; // null until the handshake completed (host side)
            public double ConnectedAt, LastRecv;
            public readonly OutStream Reliable = new OutStream(true);
            public readonly OutStream Unreliable = new OutStream(false);
            public readonly RateLimiter Rate = new RateLimiter();
            public int Malformed;
            public double MalformedSince;
            public byte Id => Info?.Id ?? NetConst.InvalidPeer;
            public OutStream Stream(Delivery d) => d == Delivery.Reliable ? Reliable : Unreliable;
        }

        /// <summary>
        /// Test hook: while a session dispatches a message or a lifecycle event, temporarily install it as
        /// <see cref="Net.Backend"/> so that <see cref="MessageContext.IsLocal"/> and <see cref="Net.LocalPeer"/>
        /// refer to the dispatching session when several sessions live in one process.
        /// </summary>
        public static bool SwapBackendDuringDispatch;

        private readonly SessionOptions _opt;
        private readonly BitWriter _scratch = new BitWriter(256);
        private readonly BitReader _reader = new BitReader();
        private readonly List<NetPeerInfo> _peers = new List<NetPeerInfo>();
        private readonly Dictionary<int, Remote> _remotes = new Dictionary<int, Remote>();
        private readonly ClockSync _clock = new ClockSync();

        private ITransport _transport;
        private SessionState _state = SessionState.Offline;
        private string _lastError, _joinAddress;
        private bool _isHost, _started;
        private byte _localPeer = NetConst.InvalidPeer;
        private double _hostEpoch, _connectStart, _nextPing, _nextPeerStats;
        private Remote _hostRemote;

        // client ping bookkeeping
        private ushort _pingSeq;
        private int _pingsSent;
        private readonly double[] _pingSentAt = new double[32];
        private readonly bool[] _pingAnswered = new bool[32];
        private readonly ushort[] _pingSeqs = new ushort[32];

        public NetSession(SessionOptions options)
        {
            _opt = options ?? throw new ArgumentNullException(nameof(options));
            CoreIds.RegisterAll();
        }

        public NetStatsCollector Stats { get; private set; } = new NetStatsCollector();
        /// <summary>The live transport (null while offline).</summary>
        public ITransport Transport => _transport;
        public ClockSync Clock => _clock;

        // ───────────────────────── INetBackend ─────────────────────────

        public bool Active => _state == SessionState.Hosting || _state == SessionState.Connected;
        public bool IsHost => _isHost;
        public byte LocalPeer => _localPeer;
        public IReadOnlyList<NetPeerInfo> Peers => _peers;

        public double Time
        {
            get
            {
                double now = _opt.Clock();
                if (_isHost) return now - _hostEpoch;
                return _clock.Time(now);
            }
        }

        private uint TimeMs { get { double t = Active ? Time : 0; return t <= 0 ? 0u : (uint)Math.Min(uint.MaxValue, t * 1000.0); } }

        public void Subscribe<T>(Action<T, MessageContext> handler) where T : struct, INetMessage => MessageBus.Subscribe(handler);
        public void Unsubscribe<T>(Action<T, MessageContext> handler) where T : struct, INetMessage => MessageBus.Unsubscribe(handler);

        public void Send<T>(in T msg, Target target, Delivery delivery) where T : struct, INetMessage
        {
            if (!Active) return;
            ushort id = MessageRegistry.GetId<T>();
            if (CoreIds.IsControl(id)) { CtLog.Error($"{typeof(T).Name}: ids below {CoreIds.End} are reserved for the session"); return; }
            if (!_isHost && MessageRegistry.TryGetAttribute(id, out var attr) && attr.HostOnly)
            {
                CtLog.Warn($"{typeof(T).Name} is HostOnly; a client may not send it (dropped)");
                return;
            }

            _scratch.Reset();
            msg.Write(_scratch);
            int len = _scratch.ByteLength;
            if (delivery == Delivery.Unreliable && len > NetConst.MaxUnreliablePayload)
                CtLog.Debug($"{typeof(T).Name}: unreliable payload {len} B exceeds {NetConst.MaxUnreliablePayload} B");

            var ctx = new BlockContext(_localPeer, target.Kind, target.Peer, TimeMs);
            if (_isHost)
            {
                foreach (var r in _remotes.Values)
                {
                    if (r.Info == null || !PacketFormat.InTarget(target.Kind, target.Peer, _localPeer, r.Info.Id)) continue;
                    r.Stream(delivery).Append(ctx, id, _scratch.Buffer, 0, len);
                    Stats.MessageOut(id, len);
                }
            }
            else if (_hostRemote != null && AnyRemoteInTarget(target))
            {
                _hostRemote.Stream(delivery).Append(ctx, id, _scratch.Buffer, 0, len);
                Stats.MessageOut(id, len);
            }

            if (PacketFormat.InTarget(target.Kind, target.Peer, _localPeer, _localPeer))
            {
                var prev = BeginDispatch();
                try { MessageBus.Dispatch(in msg, new MessageContext(_localPeer, Time, delivery)); }
                finally { EndDispatch(prev); }
            }
        }

        private bool AnyRemoteInTarget(Target target)
        {
            for (int i = 0; i < _peers.Count; i++)
            {
                byte p = _peers[i].Id;
                if (p != _localPeer && PacketFormat.InTarget(target.Kind, target.Peer, _localPeer, p)) return true;
            }
            return false;
        }

        public void Kick(byte peer, string reason)
        {
            if (!_isHost || !Active || peer == NetConst.HostPeer) return;
            var r = FindRemote(peer);
            if (r == null) return;
            Stats.Kicks++;
            KickRemote(r, string.IsNullOrEmpty(reason) ? "Kicked by host" : reason);
        }

        private void KickRemote(Remote r, string reason)
        {
            SendControl(r, new RejectMsg { Reason = reason }, Delivery.Reliable);
            FlushRemote(r);
            DropRemote(r, "kicked: " + reason, disconnectTransport: true);
        }

        // ───────────────────────── ISessionControl ─────────────────────────

        public SessionState State => _state;
        public string LastError => _lastError;
        public string TransportName => _transport?.Name ?? _opt.TransportName;

        public string JoinCode
        {
            get
            {
                if (_transport == null) return null;
                if (_isHost) return (_transport as ITransportJoinInfo)?.JoinCode;
                return _joinAddress;
            }
        }

        public void Host()
        {
            if (_state != SessionState.Offline) { CtLog.Warn("Host(): already in a session (" + _state + ")"); return; }
            if (!CheckCanStart()) return;
            _lastError = null;
            SetState(SessionState.Starting);
            try
            {
                CreateTransport();
                _transport.StartServer(_opt.MaxPlayers - 1 + Math.Max(0, _opt.SpareTransportSlots));
            }
            catch (Exception e)
            {
                Fail("Could not start hosting: " + e.Message);
                return;
            }
            if (!_transport.IsRunning) { Fail("Could not start hosting (transport not running)"); return; }

            _isHost = true;
            _localPeer = NetConst.HostPeer;
            _hostEpoch = _opt.Clock();
            _peers.Clear();
            _peers.Add(new NetPeerInfo { Id = NetConst.HostPeer, Name = SanitizeName(_opt.LocalName?.Invoke()), SteamId = _opt.LocalSteamId?.Invoke() ?? 0, IsLocal = true });
            CtLog.Info($"Hosting session on {_transport.Name}");
            SetState(SessionState.Hosting);
            StartSession();
        }

        public void Join(string address)
        {
            if (_state != SessionState.Offline) { CtLog.Warn("Join(): already in a session (" + _state + ")"); return; }
            if (string.IsNullOrWhiteSpace(address)) address = _opt.DefaultJoinAddress?.Invoke();
            if (string.IsNullOrWhiteSpace(address)) { _lastError = "No address to join"; SetState(SessionState.Offline); return; }
            if (!CheckCanStart()) return;
            _lastError = null;
            _joinAddress = address.Trim();
            _isHost = false;
            _localPeer = NetConst.InvalidPeer;
            _peers.Clear();
            SetState(SessionState.Connecting);
            try
            {
                CreateTransport();
                _connectStart = _opt.Clock();
                CtLog.Info($"Joining {_joinAddress} via {_transport.Name}");
                _transport.Connect(_joinAddress);
            }
            catch (Exception e)
            {
                Fail("Could not connect: " + e.Message);
            }
        }

        public void Leave()
        {
            if (_state == SessionState.Offline || _state == SessionState.Disconnecting) return;
            SetState(SessionState.Disconnecting);
            if (_transport != null)
            {
                try
                {
                    if (_isHost)
                    {
                        foreach (var r in SnapshotRemotes())
                        {
                            if (r.Info != null) SendControl(r, new GoodbyeMsg { Reason = "The host left the session" }, Delivery.Reliable);
                            FlushRemote(r);
                            _transport.Disconnect(r.Conn, "host left");
                        }
                    }
                    else if (_hostRemote != null)
                    {
                        SendControl(_hostRemote, new GoodbyeMsg { Reason = "left" }, Delivery.Reliable);
                        FlushRemote(_hostRemote);
                        _transport.Disconnect(_hostRemote.Conn, "left");
                    }
                }
                catch (Exception e) { CtLog.Warn("Leave: " + e.Message); }
            }
            EndSession("Left the session", isError: false);
        }

        public void InviteFriends()
        {
            if (_transport is ITransportJoinInfo j) j.InviteFriends();
        }

        // ───────────────────────── frame driving ─────────────────────────

        /// <summary>Poll the transport, run timers (handshake/peer timeouts, pings, stats) and the clock slew.</summary>
        public void Update()
        {
            if (_transport == null) return;
            try { _transport.Poll(); }
            catch (Exception e)
            {
                CtLog.Error("Transport poll failed", e);
                EndSession("Network error: " + e.Message, isError: true);
                return;
            }
            if (_transport == null) return;

            double now = _opt.Clock();
            if (_isHost) HostTimers(now); else ClientTimers(now);
            Stats.Tick(now);
        }

        /// <summary>Send every coalesced packet. Call once per frame after game code queued its messages.</summary>
        public void Flush()
        {
            if (_transport == null) return;
            foreach (var r in _remotes.Values) FlushRemote(r); // transports never raise events from Send
        }

        private void FlushRemote(Remote r)
        {
            if (_transport == null) return;
            int bytes = r.Reliable.Flush(_transport, r.Conn, out int p1) + r.Unreliable.Flush(_transport, r.Conn, out int p2);
            if (p1 + p2 > 0) Stats.PacketOut(r.Id, bytes, p1 + p2);
        }

        private void HostTimers(double now)
        {
            foreach (var r in SnapshotRemotes())
            {
                if (r.Info == null && now - r.ConnectedAt > _opt.HandshakeTimeout)
                {
                    CtLog.Info($"Connection {r.Conn}: no handshake within {_opt.HandshakeTimeout:F0}s");
                    DropRemote(r, "handshake timeout", disconnectTransport: true);
                }
                else if (r.Info != null && now - r.LastRecv > _opt.PeerTimeout)
                {
                    DropRemote(r, "timed out", disconnectTransport: true);
                }
            }

            if (now >= _nextPeerStats)
            {
                _nextPeerStats = now + 1.0;
                BroadcastPeerStats();
            }
        }

        private void ClientTimers(double now)
        {
            if (_state == SessionState.Connecting)
            {
                if (now - _connectStart > _opt.ConnectTimeout) Fail($"Connection to {_joinAddress} timed out");
                return;
            }
            if (_state != SessionState.Connected || _hostRemote == null) return;

            if (now - _hostRemote.LastRecv > _opt.PeerTimeout)
            {
                EndSession("Connection to the host timed out", isError: true);
                return;
            }
            _clock.Update(now);
            if (now >= _nextPing) SendPing(now);
            UpdateLoss(now);
        }

        // ───────────────────────── lifecycle helpers ─────────────────────────

        private bool CheckCanStart()
        {
            string err = null;
            try { err = _opt.CanStart?.Invoke(); } catch (Exception e) { err = e.Message; }
            if (err == null) return true;
            _lastError = err;
            CtLog.Warn("Cannot start a session: " + err);
            SessionControl.RaiseStateChanged(_state);
            return false;
        }

        private void CreateTransport()
        {
            if (_opt.TransportFactory == null) throw new InvalidOperationException("no transport factory");
            _transport = _opt.TransportFactory();
            _transport.Connected += OnTransportConnected;
            _transport.Disconnected += OnTransportDisconnected;
            _transport.DataReceived += OnTransportData;
            Stats = new NetStatsCollector();
            if (_opt.PublishStats) NetStats.Current = Stats;
        }

        private void StartSession()
        {
            _started = true;
            var prev = BeginDispatch();
            try { Net.RaiseSessionStarted(); }
            finally { EndDispatch(prev); }
        }

        private void Fail(string error)
        {
            CtLog.Warn(error);
            EndSession(error, isError: true);
        }

        private void EndSession(string reason, bool isError)
        {
            bool wasStarted = _started;
            Teardown();
            if (isError) _lastError = reason;
            SetState(SessionState.Offline);
            if (wasStarted)
            {
                CtLog.Info("Session ended: " + reason);
                var prev = BeginDispatch();
                try { Net.RaiseSessionEnded(reason); }
                finally { EndDispatch(prev); }
            }
        }

        private void Teardown()
        {
            var t = _transport;
            _transport = null;
            if (t != null)
            {
                t.Connected -= OnTransportConnected;
                t.Disconnected -= OnTransportDisconnected;
                t.DataReceived -= OnTransportData;
                try { t.Shutdown(); } catch (Exception e) { CtLog.Warn("Transport shutdown: " + e.Message); }
                try { t.Dispose(); } catch { }
            }
            _remotes.Clear();
            _hostRemote = null;
            _peers.Clear();
            _started = false;
            _isHost = false;
            _localPeer = NetConst.InvalidPeer;
            _pingsSent = 0;
            Array.Clear(_pingSeqs, 0, _pingSeqs.Length);
            Array.Clear(_pingAnswered, 0, _pingAnswered.Length);
        }

        private void SetState(SessionState s)
        {
            if (_state == s) return;
            _state = s;
            SessionControl.RaiseStateChanged(s);
        }

        private Remote[] SnapshotRemotes()
        {
            if (_remotes.Count == 0) return Array.Empty<Remote>();
            var a = new Remote[_remotes.Count];
            _remotes.Values.CopyTo(a, 0);
            return a;
        }

        private Remote FindRemote(byte peer)
        {
            foreach (var r in _remotes.Values) if (r.Info != null && r.Info.Id == peer) return r;
            return null;
        }

        private INetBackend BeginDispatch()
        {
            if (!SwapBackendDuringDispatch) return null;
            var prev = Net.Backend;
            Net.Backend = this;
            return prev;
        }

        private void EndDispatch(INetBackend prev)
        {
            if (SwapBackendDuringDispatch) Net.Backend = prev;
        }

        private void SendControl<T>(Remote r, in T msg, Delivery d) where T : struct, INetMessage
        {
            ushort id = MessageRegistry.GetId<T>();
            _scratch.Reset();
            msg.Write(_scratch);
            var target = _isHost ? new BlockContext(_localPeer, TargetKind.Peer, r.Id, TimeMs) : new BlockContext(_localPeer, TargetKind.Host, 0, TimeMs);
            r.Stream(d).Append(target, id, _scratch.Buffer, 0, _scratch.ByteLength);
            Stats.MessageOut(id, _scratch.ByteLength);
        }

        internal static string SanitizeName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "Player";
            var sb = new System.Text.StringBuilder(name.Length);
            foreach (char c in name.Trim()) if (!char.IsControl(c)) sb.Append(c);
            string s = sb.ToString().Trim();
            if (s.Length > 32) s = s.Substring(0, 32);
            return s.Length == 0 ? "Player" : s;
        }
    }
}
