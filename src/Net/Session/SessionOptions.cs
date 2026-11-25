using System;
using ClimbTogether.Networking.Transport;

namespace ClimbTogether.Networking.Session
{
    /// <summary>Configuration of a <see cref="NetSession"/>. Everything machine/game specific is injected (pure).</summary>
    public sealed class SessionOptions
    {
        /// <summary>Creates a fresh transport for every Host/Join.</summary>
        public Func<ITransport> TransportFactory;
        /// <summary>Shown by the UI while offline (the transport may not exist yet).</summary>
        public string TransportName = "none";

        /// <summary>Local player name (evaluated at Host/Join time).</summary>
        public Func<string> LocalName = () => "Player";
        public Func<ulong> LocalSteamId = () => 0UL;
        public string GameMvid = "unknown";
        public string ModVersion = "0.0.0";
        public Func<uint> SchemaHash = MessageRegistry.SchemaHash;
        /// <summary>Monotonic local clock in seconds.</summary>
        public Func<double> Clock = DefaultClock;

        /// <summary>Returns an error message when a session may not be started (e.g. critical patches failed).</summary>
        public Func<string> CanStart;
        /// <summary>Address used by Join(null/empty).</summary>
        public Func<string> DefaultJoinAddress = () => null;

        public int MaxPlayers = NetConst.MaxPlayers;
        /// <summary>Extra transport slots so over-capacity clients still receive a readable "full" rejection.</summary>
        public int SpareTransportSlots = 2;
        public double ConnectTimeout = 20;
        public double HandshakeTimeout = 10;
        public double PeerTimeout = 20;
        public double PingInterval = 1.0;
        /// <summary>Malformed packets within <see cref="MalformedWindow"/> seconds before a client is kicked.</summary>
        public int MalformedKickThreshold = 3;
        public double MalformedWindow = 10;
        /// <summary>Hard cap for a single message payload.</summary>
        public int MaxMessageBytes = 4 * 1024 * 1024;
        /// <summary>Hard cap for an unreliable packet from a client (anything larger is dropped unread).</summary>
        public int MaxUnreliablePacketBytes = 64 * 1024;
        /// <summary>Make this session's stats the global <see cref="NetStats.Current"/> while it runs.</summary>
        public bool PublishStats = true;

        private static readonly double TickToSec = 1.0 / System.Diagnostics.Stopwatch.Frequency;
        public static double DefaultClock() => System.Diagnostics.Stopwatch.GetTimestamp() * TickToSec;
    }

    /// <summary>Optional transport capabilities used by <see cref="ISessionControl"/>.</summary>
    public interface ITransportJoinInfo
    {
        /// <summary>What another player needs to join this host (null if not known yet).</summary>
        string JoinCode { get; }
        void InviteFriends();
    }
}
