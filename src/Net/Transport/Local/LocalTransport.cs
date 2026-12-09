using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using ClimbTogether.Networking.Session;

namespace ClimbTogether.Networking.Transport
{
    public sealed class LocalTransport : ITransport, ITransportJoinInfo, ITransportPeers
    {
        private const byte TcpData = 0, TcpToken = 1, TcpClose = 2;
        private const byte UdpData = 10, UdpBind = 11, UdpBindAck = 12;
        private const int MaxFrame = 4 * 1024 * 1024 + 64 * 1024;
        private const int MaxFrameBeforeAdmit = 16 * 1024;
        private const int MaxUdpPayload = 60 * 1024;
        private const int HostConnection = 1;

        private sealed class Conn
        {
            public int Id;
            public TcpClient Tcp;
            public NetworkStream Stream;
            public volatile uint Token;
            public volatile IPEndPoint UdpEndpoint;
            public volatile bool UdpBound;
            public readonly BlockingCollection<byte[]> SendQueue = new BlockingCollection<byte[]>();
            public Thread SendThread, RecvThread;
            public volatile bool LocallyClosed, RemoteClosed, Admitted;
            public string RemoteCloseReason;
        }

        private readonly int _defaultPort;
        private readonly string _bindAddress;
        private readonly ConcurrentDictionary<int, Conn> _conns = new ConcurrentDictionary<int, Conn>();
        private readonly List<Conn> _closing = new List<Conn>();
        private readonly object _gate = new object();
        private readonly ConcurrentQueue<TransportEvent> _incoming = new ConcurrentQueue<TransportEvent>();
        private readonly DelayLine<TransportEvent> _delay = new DelayLine<TransportEvent>(Environment.TickCount);
        private readonly Func<double> _clock = SessionOptions.DefaultClock;
        private TcpListener _listener;
        private UdpClient _udp;
        private Thread _acceptThread, _udpThread;
        private volatile bool _running, _stopping;
        private int _nextConn = 1, _maxClients, _port;
        private IPEndPoint _serverUdp;

        public NetworkSimulation Simulation;

        public LocalTransport(int defaultPort, NetworkSimulation simulation = null, string bindAddress = "0.0.0.0")
        {
            _defaultPort = defaultPort;
            _bindAddress = bindAddress;
            Simulation = simulation;
        }

        public string Name => "Local";
        public bool IsServer { get; private set; }
        public bool IsRunning => _running;
        public int Port => _port;

        public event Action<int> Connected;
        public event Action<int, string> Disconnected;
        public event Action<int, ArraySegment<byte>> DataReceived;


        public void StartServer(int maxClients)
        {
            IsServer = true;
            _maxClients = maxClients;
            var ip = IPAddress.Parse(_bindAddress);
            _listener = new TcpListener(ip, _defaultPort);
            _listener.Start();
            _port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            try
            {
                _udp = CreateUdp(new IPEndPoint(ip, _port));
            }
            catch
            {
                _listener.Stop();
                throw;
            }
            _running = true;
            _acceptThread = StartThread(AcceptLoop, "CT-Local-Accept");
            _udpThread = StartThread(UdpLoop, "CT-Local-UDP");
        }

        private void AcceptLoop()
        {
            while (_running)
            {
                TcpClient tcp;
                try { tcp = _listener.AcceptTcpClient(); }
                catch { if (_running) Thread.Sleep(10); continue; }
                try
                {
                    tcp.NoDelay = true;
                    if (_conns.Count >= _maxClients)
                    {
                        var s = tcp.GetStream();
                        var f = Frame(TcpClose, Encoding.UTF8.GetBytes("Server full"), 0, -1);
                        s.Write(f, 0, f.Length);
                        tcp.Close();
                        continue;
                    }
                    var c = new Conn { Id = Interlocked.Increment(ref _nextConn), Tcp = tcp, Stream = tcp.GetStream() };
                    var tok = new byte[4];
                    lock (_rng) _rng.NextBytes(tok);
                    c.Token = BitConverter.ToUInt32(tok, 0) | 1u;
                    _conns[c.Id] = c;
                    _incoming.Enqueue(TransportEvent.MakeConnected(c.Id));
                    c.SendQueue.Add(Frame(TcpToken, BitConverter.GetBytes(c.Token), 0, -1));
                    StartConnThreads(c);
                }
                catch (Exception e) { CtLog.Warn("Local: accept failed: " + e.Message); try { tcp.Close(); } catch { } }
            }
        }

        private readonly Random _rng = new Random();


        public void Connect(string address)
        {
            IsServer = false;
            _running = true;
            string host = address ?? "127.0.0.1";
            int port = _defaultPort;
            int colon = host.LastIndexOf(':');
            if (colon > 0 && int.TryParse(host.Substring(colon + 1), out int p)) { port = p; host = host.Substring(0, colon); }
            StartThread(() => ConnectWorker(host, port), "CT-Local-Connect");
        }

        private void ConnectWorker(string host, int port)
        {
            var c = new Conn { Id = HostConnection };
            try
            {
                IPAddress ip;
                if (!IPAddress.TryParse(host, out ip))
                {
                    ip = Array.Find(Dns.GetHostAddresses(host), a => a.AddressFamily == AddressFamily.InterNetwork)
                         ?? throw new Exception("cannot resolve " + host);
                }
                var tcp = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
                var task = tcp.ConnectAsync(ip, port);
                if (!task.Wait(5000) || !tcp.Connected) { tcp.Close(); throw new Exception("no answer from " + host + ":" + port); }
                lock (_gate)
                {
                    if (_stopping || !_running) { tcp.Close(); c.SendQueue.Dispose(); return; }
                    c.Tcp = tcp;
                    c.Stream = tcp.GetStream();
                    c.Admitted = true;
                    _serverUdp = new IPEndPoint(ip, port);
                    _udp = CreateUdp(new IPEndPoint(ip.Equals(IPAddress.Loopback) ? IPAddress.Loopback : IPAddress.Any, 0));
                    _conns[c.Id] = c;
                    StartConnThreads(c);
                    _udpThread = StartThread(UdpLoop, "CT-Local-UDP");
                }
            }
            catch (Exception e)
            {
                try { c.Tcp?.Close(); } catch { }
                c.SendQueue.Dispose();
                if (_stopping) return;
                var inner = e is AggregateException ae && ae.InnerException != null ? ae.InnerException : e;
                _incoming.Enqueue(TransportEvent.MakeDisconnected(HostConnection, "Could not connect to " + host + ":" + port + " (" + inner.Message + ")"));
            }
        }

        private void BindUdpWorker(Conn c)
        {
            for (int i = 0; i < 40 && _running && !c.UdpBound && !c.LocallyClosed; i++)
            {
                SendUdp(c, UdpBind, null, 0, 0);
                Thread.Sleep(250);
            }
        }


        private void StartConnThreads(Conn c)
        {
            c.SendThread = StartThread(() => SendLoop(c), "CT-Local-Send" + c.Id);
            c.RecvThread = StartThread(() => RecvLoop(c), "CT-Local-Recv" + c.Id);
        }

        private void SendLoop(Conn c)
        {
            try
            {
                foreach (var frame in c.SendQueue.GetConsumingEnumerable())
                    c.Stream.Write(frame, 0, frame.Length);
                c.Stream.Flush();
                if (c.LocallyClosed)
                {
                    try { c.Tcp.Client.Shutdown(SocketShutdown.Send); } catch { }
                    Thread.Sleep(50);
                }
            }
            catch (Exception e) { if (!c.LocallyClosed) CtLog.Debug("Local: send loop ended: " + e.Message); }
            finally
            {
                if (c.LocallyClosed) try { c.Tcp.Close(); } catch { }
                c.SendQueue.Dispose();
            }
        }

        private void RecvLoop(Conn c)
        {
            string reason = "Connection closed";
            var header = new byte[4];
            try
            {
                while (_running)
                {
                    if (!ReadExact(c.Stream, header, 4)) { reason = c.RemoteCloseReason ?? "Connection closed by remote"; break; }
                    int len = BitConverter.ToInt32(header, 0);
                    if (len < 1 || len > (c.Admitted ? MaxFrame : MaxFrameBeforeAdmit)) { reason = "Invalid frame"; break; }
                    var body = new byte[len];
                    if (!ReadExact(c.Stream, body, len)) { reason = c.RemoteCloseReason ?? "Connection closed by remote"; break; }
                    byte kind = body[0];
                    switch (kind)
                    {
                        case TcpData:
                            _incoming.Enqueue(TransportEvent.MakeData(c.Id, new ArraySegment<byte>(body, 1, len - 1), true));
                            break;
                        case TcpToken when !IsServer && len >= 5:
                            c.Token = BitConverter.ToUInt32(body, 1);
                            _incoming.Enqueue(TransportEvent.MakeConnected(c.Id));
                            StartThread(() => BindUdpWorker(c), "CT-Local-Bind");
                            break;
                        case TcpClose:
                            c.RemoteCloseReason = Encoding.UTF8.GetString(body, 1, len - 1);
                            break;
                    }
                }
            }
            catch (Exception e) { reason = c.RemoteCloseReason ?? ("Connection lost: " + e.Message); }

            if (!c.LocallyClosed && !c.RemoteClosed)
            {
                c.RemoteClosed = true;
                _incoming.Enqueue(TransportEvent.MakeDisconnected(c.Id, reason));
                try { c.SendQueue.CompleteAdding(); } catch (ObjectDisposedException) { }
                try { c.Tcp.Close(); } catch { }
            }
        }

        private static bool ReadExact(NetworkStream s, byte[] buf, int count)
        {
            int got = 0;
            while (got < count)
            {
                int n = s.Read(buf, got, count - got);
                if (n <= 0) return false;
                got += n;
            }
            return true;
        }

        private void UdpLoop()
        {
            var any = new IPEndPoint(IPAddress.Any, 0);
            while (_running)
            {
                byte[] d;
                IPEndPoint from = any;
                try { d = _udp.Receive(ref from); }
                catch (SocketException) { continue; }
                catch { if (!_running) break; continue; }
                if (d.Length < 5) continue;
                byte kind = d[0];
                uint token = BitConverter.ToUInt32(d, 1);
                if (IsServer)
                {
                    Conn c = null;
                    foreach (var kv in _conns) if (kv.Value.Token == token) { c = kv.Value; break; }
                    if (c == null || c.LocallyClosed || c.RemoteClosed) continue;
                    c.UdpEndpoint = from;
                    if (kind == UdpBind) SendUdp(c, UdpBindAck, null, 0, 0);
                    else if (kind == UdpData) _incoming.Enqueue(TransportEvent.MakeData(c.Id, new ArraySegment<byte>(d, 5, d.Length - 5), false));
                }
                else
                {
                    if (!_conns.TryGetValue(HostConnection, out var c) || token != c.Token || !from.Equals(_serverUdp)) continue;
                    if (kind == UdpBindAck) c.UdpBound = true;
                    else if (kind == UdpData) _incoming.Enqueue(TransportEvent.MakeData(c.Id, new ArraySegment<byte>(d, 5, d.Length - 5), false));
                }
            }
        }

        [ThreadStatic] private static byte[] _udpScratch;

        private void SendUdp(Conn c, byte kind, byte[] data, int offset, int count)
        {
            var ep = IsServer ? c.UdpEndpoint : _serverUdp;
            var udp = _udp;
            if (ep == null || udp == null) return;
            var d = _udpScratch;
            if (d == null || d.Length < 5 + count) _udpScratch = d = new byte[Math.Max(5 + count, 1500)];
            d[0] = kind;
            uint token = c.Token;
            d[1] = (byte)token; d[2] = (byte)(token >> 8); d[3] = (byte)(token >> 16); d[4] = (byte)(token >> 24);
            if (count > 0) Buffer.BlockCopy(data, offset, d, 5, count);
            try { udp.Send(d, 5 + count, ep); } catch (Exception e) { CtLog.Debug("Local: UDP send failed: " + e.Message); }
        }


        public void Send(int connectionId, ArraySegment<byte> data, bool reliable)
        {
            if (!_conns.TryGetValue(connectionId, out var c) || c.LocallyClosed || c.RemoteClosed) return;
            bool udpReady = c.Token != 0 && (IsServer ? c.UdpEndpoint != null : true);
            if (!reliable && udpReady && data.Count <= MaxUdpPayload)
            {
                SendUdp(c, UdpData, data.Array, data.Offset, data.Count);
                return;
            }
            try { c.SendQueue.Add(Frame(TcpData, data.Array, data.Offset, data.Count)); }
            catch (InvalidOperationException) { }
        }

        public void Disconnect(int connectionId, string reason)
        {
            if (!_conns.TryRemove(connectionId, out var c)) return;
            c.LocallyClosed = true;
            try
            {
                c.SendQueue.Add(Frame(TcpClose, Encoding.UTF8.GetBytes(reason ?? ""), 0, -1));
                c.SendQueue.CompleteAdding();
            }
            catch (InvalidOperationException) { }
            lock (_gate)
            {
                _closing.RemoveAll(x => x.SendThread == null || !x.SendThread.IsAlive);
                if (c.SendThread != null) _closing.Add(c);
            }
        }

        public void Admit(int connectionId)
        {
            if (_conns.TryGetValue(connectionId, out var c)) c.Admitted = true;
        }

        public ulong AuthenticatedSteamId(int connectionId) => 0UL;

        public void Poll()
        {
            double now = _clock();
            while (_incoming.TryDequeue(out var ev)) _delay.Enqueue(ev, ev.Reliable, now, Simulation);
            while (_delay.TryDequeue(now, out var e))
            {
                switch (e.Type)
                {
                    case TransportEvent.Kind.Connected:
                        if (_conns.ContainsKey(e.Connection)) Connected?.Invoke(e.Connection);
                        break;
                    case TransportEvent.Kind.Disconnected:
                        if (_conns.TryGetValue(e.Connection, out var gone) && gone.RemoteClosed) _conns.TryRemove(e.Connection, out _);
                        Disconnected?.Invoke(e.Connection, e.Reason);
                        break;
                    case TransportEvent.Kind.Data:
                        if (_conns.ContainsKey(e.Connection)) DataReceived?.Invoke(e.Connection, e.Data);
                        break;
                }
                if (!_running) break;
            }
        }

        public void Shutdown()
        {
            lock (_gate)
            {
                if (_stopping || (!_running && _listener == null && _udp == null)) return;
                _stopping = true;
            }
            foreach (var id in new List<int>(_conns.Keys)) Disconnect(id, "shutdown");
            List<Thread> threads;
            lock (_gate)
            {
                threads = new List<Thread>(_closing.Count);
                foreach (var c in _closing) threads.Add(c.SendThread);
                _closing.Clear();
            }
            foreach (var t in threads) t.Join(500);
            _running = false;
            try { _listener?.Stop(); } catch { }
            try { _udp?.Close(); } catch { }
            _listener = null;
            _udp = null;
            while (_incoming.TryDequeue(out _)) { }
            _delay.Clear();
        }

        public void Dispose() => Shutdown();


        public string JoinCode => IsServer && _running ? LanAddress() + ":" + _port : null;

        public void InviteFriends() { }

        private string LanAddress()
        {
            if (_bindAddress != "0.0.0.0") return _bindAddress;
            try
            {
                foreach (var a in Dns.GetHostAddresses(Dns.GetHostName()))
                    if (a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a)) return a.ToString();
            }
            catch { }
            return "127.0.0.1";
        }


        private static byte[] Frame(byte kind, byte[] data, int offset, int count)
        {
            if (count < 0) count = data.Length - offset;
            var f = new byte[5 + count];
            BitConverter.GetBytes(count + 1).CopyTo(f, 0);
            f[4] = kind;
            if (count > 0) Buffer.BlockCopy(data, offset, f, 5, count);
            return f;
        }

        private static UdpClient CreateUdp(IPEndPoint bind)
        {
            var u = new UdpClient(AddressFamily.InterNetwork);
            try
            {
                const int SIO_UDP_CONNRESET = -1744830452;
                if (Environment.OSVersion.Platform == PlatformID.Win32NT) u.Client.IOControl(SIO_UDP_CONNRESET, new byte[4], null);
            }
            catch { }
            u.Client.Bind(bind);
            return u;
        }

        private static Thread StartThread(ThreadStart fn, string name)
        {
            var t = new Thread(fn) { IsBackground = true, Name = name };
            t.Start();
            return t;
        }
    }
}
