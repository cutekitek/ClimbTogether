using System;

namespace ClimbTogether.Networking.Transport
{
    public interface ITransport : IDisposable
    {
        string Name { get; }
        bool IsServer { get; }
        bool IsRunning { get; }

        void StartServer(int maxClients);

        void Connect(string address);

        void Send(int connectionId, ArraySegment<byte> data, bool reliable);

        void Disconnect(int connectionId, string reason);

        void Poll();

        void Shutdown();

        event Action<int> Connected;
        event Action<int, string> Disconnected;
        event Action<int, ArraySegment<byte>> DataReceived;
    }

    public interface ITransportPeers
    {
        void Admit(int connectionId);

        ulong AuthenticatedSteamId(int connectionId);
    }

    public sealed class NetworkSimulation
    {
        public int LatencyMs;
        public int JitterMs;
        public float LossPercent;
        public bool Enabled => LatencyMs > 0 || JitterMs > 0 || LossPercent > 0;
    }
}
