using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using ClimbTogether.Networking.Session;
using Steamworks;
using Steamworks.Data;

namespace ClimbTogether.Networking.Transport
{
    public sealed class SteamTransport : ITransport, ITransportJoinInfo, ITransportPeers
    {
        public const int VirtualPort = 27791;
        private const byte FragWhole = 0, FragFirst = 1, FragMore = 2;
        private const int FragmentSize = 64 * 1024;
        private const int MaxReassembly = 4 * 1024 * 1024 + 64 * 1024;
        private const int MaxBeforeAdmit = 16 * 1024;
        private const int CloseReasonApp = 1000;
        private const int HostConnection = 1;

        public static event Action<string> JoinRequested;

        private sealed class Peer
        {
            public int Id;
            public Connection Conn;
            public readonly Queue<byte[]> Pending = new Queue<byte[]>();
            public byte[] Reassembly;
            public int ReassemblyFill;
            public ulong SteamId;
            public bool Closed, Admitted;
        }

        private readonly string _modVersion;
        private readonly Dictionary<int, Peer> _peers = new Dictionary<int, Peer>();
        private readonly Dictionary<uint, int> _byConnection = new Dictionary<uint, int>();
        private readonly Queue<TransportEvent> _events = new Queue<TransportEvent>();
        private readonly ConcurrentQueue<Action> _mainThread = new ConcurrentQueue<Action>();
        private SocketManager _socket;
        private ConnectionManager _client;
        private Lobby? _lobby;
        private int _nextId = 1, _maxClients;
        private volatile bool _shutdown;
        private byte[] _sendScratch = new byte[2048];

        public SteamTransport(string modVersion)
        {
            _modVersion = modVersion;
            if (!SteamClient.IsValid) throw new InvalidOperationException("Steam is not running (start the game through Steam, or use the Local transport)");
            try { SteamNetworkingUtils.InitRelayNetworkAccess(); } catch (Exception e) { CtLog.Warn("InitRelayNetworkAccess: " + e.Message); }
        }

        public string Name => "Steam";
        public bool IsServer { get; private set; }
        public bool IsRunning { get; private set; }
        public ulong LobbyId => _lobby.HasValue ? _lobby.Value.Id.Value : 0UL;

        public event Action<int> Connected;
        public event Action<int, string> Disconnected;
        public event Action<int, ArraySegment<byte>> DataReceived;


        public void StartServer(int maxClients)
        {
            IsServer = true;
            _maxClients = maxClients;
            _socket = SteamNetworkingSockets.CreateRelaySocket(VirtualPort, new SocketCallbacks(this));
            if (_socket == null) throw new InvalidOperationException("CreateRelaySocket failed");
            IsRunning = true;
            SteamPresence.Set(SteamClient.SteamId.Value, 0);
            CtLog.Info($"Steam: listening on relay virtual port {VirtualPort} as {SteamClient.SteamId.Value}");

            SteamMatchmaking.CreateLobbyAsync(NetConst.MaxPlayers).ContinueWith(t =>
            {
                var lobby = t.Status == System.Threading.Tasks.TaskStatus.RanToCompletion ? t.Result : null;
                _mainThread.Enqueue(() => OnLobbyCreated(lobby));
                if (_shutdown) RunMainThreadQueue();
            });
        }

        private void OnLobbyCreated(Lobby? created)
        {
            if (!created.HasValue) { CtLog.Warn("Steam: lobby creation failed; friends can still join by your SteamID64 " + SteamClient.SteamId.Value); return; }
            var lobby = created.Value;
            if (_shutdown) { lobby.Leave(); return; }
            _lobby = lobby;
            lobby.SetFriendsOnly();
            lobby.SetJoinable(true);
            lobby.SetData("ct_version", _modVersion ?? "");
            lobby.SetData("ct_protocol", NetConst.ProtocolVersion.ToString());
            lobby.SetData("ct_host", SteamClient.SteamId.Value.ToString());
            SteamPresence.Set(SteamClient.SteamId.Value, lobby.Id.Value);
            CtLog.Info("Steam: lobby " + lobby.Id.Value + " created (friends only)");
        }

        private sealed class SocketCallbacks : ISocketManager
        {
            private readonly SteamTransport _t;
            public SocketCallbacks(SteamTransport t) { _t = t; }

            public void OnConnecting(Connection connection, ConnectionInfo info)
            {
                if (_t._shutdown || _t._peers.Count >= _t._maxClients)
                {
                    connection.Close(false, CloseReasonApp, "Server full");
                    return;
                }
                connection.Accept();
            }

            public void OnConnected(Connection connection, ConnectionInfo info)
            {
                var p = new Peer { Id = ++_t._nextId, Conn = connection, SteamId = info.Identity.SteamId.Value };
                _t._peers[p.Id] = p;
                _t._byConnection[connection.Id] = p.Id;
                CtLog.Debug($"Steam: connection {connection.Id} from {info.Identity.SteamId.Value} → #{p.Id}");
                _t._events.Enqueue(TransportEvent.MakeConnected(p.Id));
            }

            public void OnDisconnected(Connection connection, ConnectionInfo info)
            {
                if (_t._byConnection.TryGetValue(connection.Id, out int id))
                {
                    _t._byConnection.Remove(connection.Id);
                    if (_t._peers.TryGetValue(id, out var p)) p.Closed = true;
                    _t._events.Enqueue(TransportEvent.MakeDisconnected(id, DescribeEnd(info)));
                }
                connection.Close();
            }

            public void OnMessage(Connection connection, NetIdentity identity, IntPtr data, int size, long messageNum, long recvTime, int channel)
            {
                if (_t._byConnection.TryGetValue(connection.Id, out int id)) _t.Incoming(id, data, size);
            }
        }


        public void Connect(string address)
        {
            IsServer = false;
            IsRunning = true;
            if (!TryParseSteamAddress(address, out ulong id))
            {
                FailConnect("'" + address + "' is not a Steam lobby id or SteamID64");
                return;
            }
            if (IsLobbyId(id))
            {
                CtLog.Info("Steam: joining lobby " + id);
                SteamMatchmaking.JoinLobbyAsync(id).ContinueWith(t =>
                {
                    var lobby = t.Status == System.Threading.Tasks.TaskStatus.RanToCompletion ? t.Result : null;
                    _mainThread.Enqueue(() => OnLobbyJoined(lobby, id));
                    if (_shutdown) RunMainThreadQueue();
                });
            }
            else ConnectTo(id);
        }

        private void OnLobbyJoined(Lobby? joined, ulong requested)
        {
            if (_shutdown) { joined?.Leave(); return; }
            if (!joined.HasValue) { FailConnect("Could not join Steam lobby " + requested + " (closed, full or not a friend)"); return; }
            var lobby = joined.Value;
            _lobby = lobby;
            string proto = lobby.GetData("ct_protocol");
            if (!string.IsNullOrEmpty(proto) && proto != NetConst.ProtocolVersion.ToString())
            {
                FailConnect($"Host runs ClimbTogether {lobby.GetData("ct_version")} (protocol {proto}); you have protocol {NetConst.ProtocolVersion}. Install the same version.");
                return;
            }
            ulong host = ulong.TryParse(lobby.GetData("ct_host"), out ulong h) && h != 0 ? h : lobby.Owner.Id.Value;
            SteamPresence.Set(host, lobby.Id.Value);
            ConnectTo(host);
        }

        private void ConnectTo(ulong host)
        {
            if (host == SteamClient.SteamId.Value) { FailConnect("You cannot join your own session"); return; }
            CtLog.Info("Steam: connecting to " + host + " via relay");
            _client = SteamNetworkingSockets.ConnectRelay(host, VirtualPort, new ClientCallbacks(this));
            if (_client == null) { FailConnect("ConnectRelay failed"); return; }
            _peers[HostConnection] = new Peer { Id = HostConnection, Conn = _client.Connection, SteamId = host, Admitted = true };
        }

        private void FailConnect(string reason)
        {
            _peers.Remove(HostConnection);
            _events.Enqueue(TransportEvent.MakeDisconnected(HostConnection, reason));
        }

        private sealed class ClientCallbacks : IConnectionManager
        {
            private readonly SteamTransport _t;
            public ClientCallbacks(SteamTransport t) { _t = t; }
            public void OnConnecting(ConnectionInfo info) { }

            public void OnConnected(ConnectionInfo info)
            {
                if (_t._client != null && _t._peers.TryGetValue(HostConnection, out var p)) p.Conn = _t._client.Connection;
                _t._events.Enqueue(TransportEvent.MakeConnected(HostConnection));
            }

            public void OnDisconnected(ConnectionInfo info)
            {
                if (_t._peers.TryGetValue(HostConnection, out var p) && !p.Closed)
                {
                    p.Closed = true;
                    _t._events.Enqueue(TransportEvent.MakeDisconnected(HostConnection, DescribeEnd(info)));
                }
                try { _t._client?.Close(); } catch { }
            }

            public void OnMessage(IntPtr data, int size, long messageNum, long recvTime, int channel) => _t.Incoming(HostConnection, data, size);
        }


        private void Incoming(int id, IntPtr data, int size)
        {
            if (size < 1 || !_peers.TryGetValue(id, out var p) || p.Closed) return;
            int limit = p.Admitted ? MaxReassembly : MaxBeforeAdmit;
            switch (Marshal.ReadByte(data))
            {
                case FragWhole:
                {
                    if (size - 1 > limit) { CtLog.Warn("Steam: oversized message from #" + id); return; }
                    var d = new byte[size - 1];
                    Marshal.Copy(IntPtr.Add(data, 1), d, 0, d.Length);
                    _events.Enqueue(TransportEvent.MakeData(id, new ArraySegment<byte>(d), true));
                    break;
                }
                case FragFirst:
                {
                    if (size < 5) return;
                    int total = Marshal.ReadInt32(data, 1);
                    if (total <= 0 || total > limit) { CtLog.Warn("Steam: bad fragment header"); return; }
                    p.Reassembly = new byte[total];
                    p.ReassemblyFill = 0;
                    Append(p, id, data, 5, size - 5);
                    break;
                }
                case FragMore:
                    if (p.Reassembly != null) Append(p, id, data, 1, size - 1);
                    break;
            }
        }

        private void Append(Peer p, int id, IntPtr src, int offset, int count)
        {
            if (p.ReassemblyFill + count > p.Reassembly.Length) { CtLog.Warn("Steam: fragment overflow"); p.Reassembly = null; return; }
            Marshal.Copy(IntPtr.Add(src, offset), p.Reassembly, p.ReassemblyFill, count);
            p.ReassemblyFill += count;
            if (p.ReassemblyFill == p.Reassembly.Length)
            {
                _events.Enqueue(TransportEvent.MakeData(id, new ArraySegment<byte>(p.Reassembly), true));
                p.Reassembly = null;
            }
        }

        public void Send(int connectionId, ArraySegment<byte> data, bool reliable)
        {
            if (!_peers.TryGetValue(connectionId, out var p) || p.Closed) return;
            if (!reliable || (data.Count + 1 <= FragmentSize && p.Pending.Count == 0))
            {
                if (_sendScratch.Length < data.Count + 1) _sendScratch = new byte[Math.Max(data.Count + 1, _sendScratch.Length * 2)];
                _sendScratch[0] = FragWhole;
                Buffer.BlockCopy(data.Array, data.Offset, _sendScratch, 1, data.Count);
                var r = p.Conn.SendMessage(_sendScratch, 0, data.Count + 1, (reliable ? SendType.Reliable : SendType.Unreliable) | SendType.NoNagle);
                if (!reliable || r != Result.LimitExceeded)
                {
                    if (reliable && r != Result.OK) CtLog.Warn("Steam: reliable send failed: " + r);
                    return;
                }
            }
            if (data.Count + 1 <= FragmentSize)
            {
                var d = new byte[data.Count + 1];
                d[0] = FragWhole;
                Buffer.BlockCopy(data.Array, data.Offset, d, 1, data.Count);
                p.Pending.Enqueue(d);
            }
            else
            {
                for (int off = 0; off < data.Count; off += FragmentSize)
                {
                    int n = Math.Min(FragmentSize, data.Count - off);
                    bool first = off == 0;
                    var d = new byte[n + (first ? 5 : 1)];
                    d[0] = first ? FragFirst : FragMore;
                    if (first) BitConverter.GetBytes(data.Count).CopyTo(d, 1);
                    Buffer.BlockCopy(data.Array, data.Offset + off, d, first ? 5 : 1, n);
                    p.Pending.Enqueue(d);
                }
            }
            PumpReliable(p);
        }

        private static void PumpReliable(Peer p)
        {
            while (p.Pending.Count > 0)
            {
                var d = p.Pending.Peek();
                var r = p.Conn.SendMessage(d, 0, d.Length, SendType.Reliable | SendType.NoNagle);
                if (r == Result.LimitExceeded) return;
                p.Pending.Dequeue();
                if (r != Result.OK) CtLog.Warn("Steam: reliable send failed: " + r);
            }
        }

        public void Disconnect(int connectionId, string reason)
        {
            if (!_peers.TryGetValue(connectionId, out var p)) return;
            _peers.Remove(connectionId);
            if (p.Closed) return;
            PumpReliable(p);
            if (p.Pending.Count > 0) CtLog.Warn($"Steam: closing #{connectionId} with {p.Pending.Count} unsent fragments");
            _byConnection.Remove(p.Conn.Id);
            p.Conn.Close(true, CloseReasonApp, string.IsNullOrEmpty(reason) ? "closed" : reason);
        }

        public void Admit(int connectionId)
        {
            if (_peers.TryGetValue(connectionId, out var p)) p.Admitted = true;
        }

        public ulong AuthenticatedSteamId(int connectionId) => _peers.TryGetValue(connectionId, out var p) ? p.SteamId : 0UL;

        private void RunMainThreadQueue()
        {
            while (_mainThread.TryDequeue(out var a))
            {
                try { a(); } catch (Exception e) { CtLog.Error("Steam async continuation", e); }
            }
        }

        public void Poll()
        {
            RunMainThreadQueue();
            try
            {
                _socket?.Receive();
                _client?.Receive();
            }
            catch (Exception e) { CtLog.Error("Steam receive", e); }
            foreach (var p in _peers.Values) if (p.Pending.Count > 0 && !p.Closed) PumpReliable(p);

            while (_events.Count > 0 && !_shutdown)
            {
                var e = _events.Dequeue();
                switch (e.Type)
                {
                    case TransportEvent.Kind.Connected:
                        if (_peers.ContainsKey(e.Connection)) Connected?.Invoke(e.Connection);
                        break;
                    case TransportEvent.Kind.Disconnected:
                        if (_peers.TryGetValue(e.Connection, out var gone) && gone.Closed) _peers.Remove(e.Connection);
                        Disconnected?.Invoke(e.Connection, e.Reason);
                        break;
                    case TransportEvent.Kind.Data:
                        if (_peers.ContainsKey(e.Connection)) DataReceived?.Invoke(e.Connection, e.Data);
                        break;
                }
            }
        }

        public void Shutdown()
        {
            if (_shutdown) return;
            _shutdown = true;
            foreach (var id in new List<int>(_peers.Keys)) { try { Disconnect(id, "shutdown"); } catch { } }
            try { _socket?.Close(); } catch { }
            try { _client?.Close(true, CloseReasonApp, "shutdown"); } catch { }
            try { _lobby?.Leave(); } catch { }
            _socket = null; _client = null; _lobby = null;
            _events.Clear();
            IsRunning = false;
            SteamPresence.Clear();
            RunMainThreadQueue();
        }

        public void Dispose() => Shutdown();


        public string JoinCode => IsServer ? (_lobby.HasValue ? _lobby.Value.Id.Value.ToString() : SteamClient.SteamId.Value.ToString()) : null;

        public void InviteFriends()
        {
            if (_lobby.HasValue) SteamFriends.OpenGameInviteOverlay(_lobby.Value.Id);
            else CtLog.Warn("Steam: no lobby yet; share your SteamID64 instead: " + SteamClient.SteamId.Value);
        }


        private static string DescribeEnd(ConnectionInfo info) => "Steam connection ended (" + info.EndReason + ")";

        public static bool TryParseSteamAddress(string address, out ulong id)
        {
            id = 0;
            if (string.IsNullOrWhiteSpace(address)) return false;
            string s = address.Trim();
            int i = s.Length;
            while (i > 0 && char.IsDigit(s[i - 1])) i--;
            return ulong.TryParse(s.Substring(i), out id) && id != 0;
        }

        public static bool IsLobbyId(ulong id) => ((id >> 52) & 0xF) == 8;


        private static bool _hooked;

        public static void HookJoinRequests()
        {
            if (_hooked) return;
            _hooked = true;
            SteamFriends.OnGameLobbyJoinRequested += (lobby, friend) => RaiseJoin(lobby.Id.Value.ToString(), "lobby invite from " + friend.Value);
            SteamFriends.OnGameRichPresenceJoinRequested += (friend, connect) =>
            {
                if (TryParseSteamAddress(connect, out ulong id)) RaiseJoin(id.ToString(), "rich presence join via " + friend.Name);
            };
        }

        private static void RaiseJoin(string address, string why)
        {
            CtLog.Info("Steam: join requested (" + why + ") → " + address);
            try { JoinRequested?.Invoke(address); } catch (Exception e) { CtLog.Error("JoinRequested handler", e); }
        }
    }
}
