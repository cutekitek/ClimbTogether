using System;

namespace ClimbTogether.Networking.Transport
{
    /// <summary>
    /// Raw connection-oriented transport. The session layer sits on top and owns framing, peers and routing.
    /// Implementations: SteamTransport (release: Steam Networking Sockets relay + lobbies),
    /// LocalTransport (dev: TCP reliable + UDP unreliable, simulated latency/loss), LoopbackTransport (unit tests).
    ///
    /// Threading: all events fire from <see cref="Poll"/>, which the session calls on the Unity main thread.
    /// Connection ids are transport-local ints (never sent on the wire).
    /// </summary>
    public interface ITransport : IDisposable
    {
        string Name { get; }
        bool IsServer { get; }
        bool IsRunning { get; }

        /// <summary>Start listening. <paramref name="maxClients"/> excludes the host itself.</summary>
        void StartServer(int maxClients);

        /// <summary>Connect to a host. Address format is transport specific ("127.0.0.1:27777", or a SteamID64).</summary>
        void Connect(string address);

        /// <summary>Queue a message. Reliable = ordered and guaranteed; unreliable may drop/reorder.</summary>
        void Send(int connectionId, ArraySegment<byte> data, bool reliable);

        void Disconnect(int connectionId, string reason);

        /// <summary>Pump network events; raises the events below synchronously.</summary>
        void Poll();

        void Shutdown();

        /// <summary>Server: a client connected. Client: connection to the host established (id of the host connection).</summary>
        event Action<int> Connected;
        event Action<int, string> Disconnected;
        /// <summary>The segment is only valid during the callback; copy if kept.</summary>
        event Action<int, ArraySegment<byte>> DataReceived;
    }

    /// <summary>Simulated network conditions for dev transports.</summary>
    public sealed class NetworkSimulation
    {
        public int LatencyMs;      // one-way added latency
        public int JitterMs;       // +/- random jitter
        public float LossPercent;  // unreliable drop chance 0..100
        public bool Enabled => LatencyMs > 0 || JitterMs > 0 || LossPercent > 0;
    }
}
