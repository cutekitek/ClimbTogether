using System;
using ClimbTogether.Networking.Transport;

namespace ClimbTogether.Networking.Session
{
    public sealed class SessionOptions
    {
        public Func<ITransport> TransportFactory;
        public string TransportName = "none";

        public Func<string> LocalName = () => "Player";
        public Func<ulong> LocalSteamId = () => 0UL;
        public string GameMvid = "unknown";
        public string ModVersion = "0.0.0";
        public Func<uint> SchemaHash = MessageRegistry.SchemaHash;
        public Func<double> Clock = DefaultClock;

        public Func<string> CanStart;
        public Func<string> DefaultJoinAddress = () => null;

        public int MaxPlayers = NetConst.MaxPlayers;
        public int SpareTransportSlots = 2;
        public double ConnectTimeout = 20;
        public double HandshakeTimeout = 10;
        public double PeerTimeout = 20;
        public double PingInterval = 1.0;
        public int MalformedKickThreshold = 3;
        public double MalformedWindow = 10;
        public int MaxMessageBytes = 4 * 1024 * 1024;
        public int MaxUnreliablePacketBytes = 64 * 1024;
        public bool PublishStats = true;

        private static readonly double TickToSec = 1.0 / System.Diagnostics.Stopwatch.Frequency;
        public static double DefaultClock() => System.Diagnostics.Stopwatch.GetTimestamp() * TickToSec;
    }

    public interface ITransportJoinInfo
    {
        string JoinCode { get; }
        void InviteFriends();
    }
}
