using System;
using System.Collections.Generic;

namespace ClimbTogether.Networking.Transport
{
    /// <summary>
    /// In-memory "network" for unit tests: servers register under an address string, transports connect to it.
    /// All timing comes from <see cref="Clock"/> so tests can run on a deterministic manual clock.
    /// </summary>
    public sealed class LoopbackNetwork
    {
        public readonly Func<double> Clock;
        internal readonly Dictionary<string, LoopbackTransport> Servers = new Dictionary<string, LoopbackTransport>();
        private int _seed = 1;

        public LoopbackNetwork(Func<double> clock = null)
        {
            Clock = clock ?? (() => System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency);
        }

        internal int NextSeed() => _seed++ * 7919;
    }

    /// <summary>
    /// Pure in-memory transport. <see cref="Simulation"/> applies to the packets this end SENDS, so asymmetric
    /// links are modelled by giving the two ends different settings. Reliable data and disconnects are delivered
    /// in order; unreliable data may be dropped or reordered by jitter.
    /// </summary>
    public sealed class LoopbackTransport : ITransport
    {
        private sealed class Link { public LoopbackTransport Remote; public int RemoteConn; }

        private readonly LoopbackNetwork _net;
        private readonly string _address;
        private readonly Dictionary<int, Link> _links = new Dictionary<int, Link>();
        internal readonly DelayLine<TransportEvent> Inbound;
        private int _nextConn = 1, _maxClients;

        /// <summary>Applied to outgoing packets (may be changed at any time).</summary>
        public NetworkSimulation Simulation;

        /// <param name="address">Address this transport listens on when it is a server.</param>
        public LoopbackTransport(LoopbackNetwork net, string address = "loopback", NetworkSimulation simulation = null)
        {
            _net = net ?? throw new ArgumentNullException(nameof(net));
            _address = address;
            Simulation = simulation;
            Inbound = new DelayLine<TransportEvent>(net.NextSeed());
        }

        public string Name => "Loopback";
        public bool IsServer { get; private set; }
        public bool IsRunning { get; private set; }
        public int ConnectionCount => _links.Count;

        public event Action<int> Connected;
        public event Action<int, string> Disconnected;
        public event Action<int, ArraySegment<byte>> DataReceived;

        public void StartServer(int maxClients)
        {
            if (_net.Servers.ContainsKey(_address)) throw new InvalidOperationException("address in use: " + _address);
            _net.Servers[_address] = this;
            _maxClients = maxClients;
            IsServer = true;
            IsRunning = true;
        }

        public void Connect(string address)
        {
            IsServer = false;
            IsRunning = true;
            double now = _net.Clock();
            if (!_net.Servers.TryGetValue(address ?? "", out var server) || !server.IsRunning)
            {
                Inbound.Enqueue(TransportEvent.MakeDisconnected(1, "No host at " + address), true, now, null);
                return;
            }
            if (server._links.Count >= server._maxClients)
            {
                Inbound.Enqueue(TransportEvent.MakeDisconnected(1, "Server full"), true, now, null);
                return;
            }
            int mine = _nextConn++;
            int theirs = server._nextConn++;
            _links[mine] = new Link { Remote = server, RemoteConn = theirs };
            server._links[theirs] = new Link { Remote = this, RemoteConn = mine };
            server.Inbound.Enqueue(TransportEvent.MakeConnected(theirs), true, now, Simulation);
            Inbound.Enqueue(TransportEvent.MakeConnected(mine), true, now, server.Simulation);
        }

        public void Send(int connectionId, ArraySegment<byte> data, bool reliable)
        {
            if (!_links.TryGetValue(connectionId, out var link)) return;
            var copy = new byte[data.Count];
            Buffer.BlockCopy(data.Array, data.Offset, copy, 0, data.Count);
            link.Remote.Inbound.Enqueue(TransportEvent.MakeData(link.RemoteConn, copy, reliable), reliable, _net.Clock(), Simulation);
        }

        public void Disconnect(int connectionId, string reason)
        {
            if (!_links.TryGetValue(connectionId, out var link)) return;
            _links.Remove(connectionId);
            link.Remote.Inbound.Enqueue(TransportEvent.MakeDisconnected(link.RemoteConn, reason ?? "disconnected"), true, _net.Clock(), Simulation);
        }

        public void Poll()
        {
            double now = _net.Clock();
            while (IsRunning && Inbound.TryDequeue(now, out var ev))
            {
                switch (ev.Type)
                {
                    case TransportEvent.Kind.Connected:
                        if (_links.ContainsKey(ev.Connection)) Connected?.Invoke(ev.Connection);
                        break;
                    case TransportEvent.Kind.Disconnected:
                        // Connection 1 without a link = failed connect attempt.
                        if (_links.Remove(ev.Connection) || (!IsServer && _links.Count == 0 && ev.Connection == 1))
                            Disconnected?.Invoke(ev.Connection, ev.Reason);
                        break;
                    case TransportEvent.Kind.Data:
                        if (_links.ContainsKey(ev.Connection)) DataReceived?.Invoke(ev.Connection, new ArraySegment<byte>(ev.Data));
                        break;
                }
            }
        }

        public void Shutdown()
        {
            foreach (var id in new List<int>(_links.Keys)) Disconnect(id, "shutdown");
            if (IsServer && _net.Servers.TryGetValue(_address, out var s) && s == this) _net.Servers.Remove(_address);
            IsRunning = false;
            Inbound.Clear();
        }

        public void Dispose() => Shutdown();
    }
}
