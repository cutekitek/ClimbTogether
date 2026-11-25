using System.Collections.Generic;

namespace ClimbTogether.Networking.Session
{
    /// <summary>
    /// Session-internal control messages (ids MsgIds.CoreBase + 0..15). They are registered in the
    /// <see cref="MessageRegistry"/> (so they take part in the schema hash and reserve their ids) but are handled
    /// by <see cref="NetSession"/> itself: they are never dispatched through the MessageBus and never relayed.
    /// Wire ids of these messages must never change: Hello / Reject are what lets mismatched builds explain
    /// themselves to each other.
    /// </summary>
    internal static class CoreIds
    {
        public const ushort Hello = MsgIds.CoreBase + 0;
        public const ushort Welcome = MsgIds.CoreBase + 1;
        public const ushort Reject = MsgIds.CoreBase + 2;
        public const ushort PeerJoined = MsgIds.CoreBase + 3;
        public const ushort PeerLeft = MsgIds.CoreBase + 4;
        public const ushort Ping = MsgIds.CoreBase + 5;
        public const ushort Pong = MsgIds.CoreBase + 6;
        public const ushort PeerStats = MsgIds.CoreBase + 7;
        public const ushort Goodbye = MsgIds.CoreBase + 8;
        /// <summary>Ids below this are session control messages.</summary>
        public const ushort End = MsgIds.CoreBase + 16;

        public static bool IsControl(ushort id) => id < End;

        public static void RegisterAll()
        {
            MessageRegistry.Ensure<HelloMsg>();
            MessageRegistry.Ensure<WelcomeMsg>();
            MessageRegistry.Ensure<RejectMsg>();
            MessageRegistry.Ensure<PeerJoinedMsg>();
            MessageRegistry.Ensure<PeerLeftMsg>();
            MessageRegistry.Ensure<PingMsg>();
            MessageRegistry.Ensure<PongMsg>();
            MessageRegistry.Ensure<PeerStatsMsg>();
            MessageRegistry.Ensure<GoodbyeMsg>();
        }
    }

    /// <summary>Client → host: first message on a new connection.</summary>
    [NetMessage(CoreIds.Hello)]
    public struct HelloMsg : INetMessage
    {
        public byte Protocol;
        public uint Schema;
        public string GameMvid;
        public string ModVersion;
        public string Name;
        public ulong SteamId;

        public void Write(BitWriter w)
        {
            w.WriteByte(Protocol); w.WriteUInt(Schema); w.WriteString(GameMvid, 64); w.WriteString(ModVersion, 32);
            w.WriteString(Name, 64); w.WriteULong(SteamId);
        }

        public void Read(BitReader r)
        {
            Protocol = r.ReadByte(); Schema = r.ReadUInt(); GameMvid = r.ReadString(64); ModVersion = r.ReadString(32);
            Name = r.ReadString(64); SteamId = r.ReadULong();
        }
    }

    public struct PeerEntry
    {
        public byte Id;
        public string Name;
        public ulong SteamId;
        public void Write(BitWriter w) { w.WriteByte(Id); w.WriteString(Name, 64); w.WriteULong(SteamId); }
        public void Read(BitReader r) { Id = r.ReadByte(); Name = r.ReadString(64); SteamId = r.ReadULong(); }
    }

    /// <summary>Host → client: handshake accepted.</summary>
    [NetMessage(CoreIds.Welcome, HostOnly = true)]
    public struct WelcomeMsg : INetMessage
    {
        public byte YourId;
        public double HostTime;
        public List<PeerEntry> Peers;

        public void Write(BitWriter w)
        {
            w.WriteByte(YourId); w.WriteDouble(HostTime);
            int n = Peers?.Count ?? 0;
            w.WriteByte((byte)n);
            for (int i = 0; i < n; i++) Peers[i].Write(w);
        }

        public void Read(BitReader r)
        {
            YourId = r.ReadByte(); HostTime = r.ReadDouble();
            int n = r.ReadByte();
            if (n > NetConst.MaxPlayers) { Peers = new List<PeerEntry>(); r.ReadBytes(-1); return; } // ReadBytes(-1) flags Overflow
            Peers = new List<PeerEntry>(n);
            for (int i = 0; i < n && !r.Overflow; i++) { var e = default(PeerEntry); e.Read(r); Peers.Add(e); }
        }
    }

    /// <summary>Host → client: handshake refused, or kicked. The connection is closed right after.</summary>
    [NetMessage(CoreIds.Reject, HostOnly = true)]
    public struct RejectMsg : INetMessage
    {
        public string Reason;
        public void Write(BitWriter w) => w.WriteString(Reason, 256);
        public void Read(BitReader r) => Reason = r.ReadString(256);
    }

    [NetMessage(CoreIds.PeerJoined, HostOnly = true)]
    public struct PeerJoinedMsg : INetMessage
    {
        public PeerEntry Peer;
        public void Write(BitWriter w) => Peer.Write(w);
        public void Read(BitReader r) => Peer.Read(r);
    }

    [NetMessage(CoreIds.PeerLeft, HostOnly = true)]
    public struct PeerLeftMsg : INetMessage
    {
        public byte Id;
        public string Reason;
        public void Write(BitWriter w) { w.WriteByte(Id); w.WriteString(Reason, 128); }
        public void Read(BitReader r) { Id = r.ReadByte(); Reason = r.ReadString(128); }
    }

    /// <summary>Client → host (unreliable, ~1 Hz). Carries the client's own RTT/loss for the host's stats.</summary>
    [NetMessage(CoreIds.Ping)]
    public struct PingMsg : INetMessage
    {
        public ushort Seq;
        public double ClientTime;
        public ushort RttMs;
        public byte LossPct;
        public void Write(BitWriter w) { w.WriteUShort(Seq); w.WriteDouble(ClientTime); w.WriteUShort(RttMs); w.WriteByte(LossPct); }
        public void Read(BitReader r) { Seq = r.ReadUShort(); ClientTime = r.ReadDouble(); RttMs = r.ReadUShort(); LossPct = r.ReadByte(); }
    }

    /// <summary>Host → client: echo of a ping plus the host session time when it was answered.</summary>
    [NetMessage(CoreIds.Pong, HostOnly = true)]
    public struct PongMsg : INetMessage
    {
        public ushort Seq;
        public double ClientTime;
        public double HostTime;
        public void Write(BitWriter w) { w.WriteUShort(Seq); w.WriteDouble(ClientTime); w.WriteDouble(HostTime); }
        public void Read(BitReader r) { Seq = r.ReadUShort(); ClientTime = r.ReadDouble(); HostTime = r.ReadDouble(); }
    }

    /// <summary>Host → clients (1 Hz): every peer's RTT/loss to the host, for scoreboards / overlays.</summary>
    [NetMessage(CoreIds.PeerStats, HostOnly = true)]
    public struct PeerStatsMsg : INetMessage
    {
        public byte Count;
        public byte[] Ids;
        public ushort[] Rtt;
        public byte[] Loss;

        public void Write(BitWriter w)
        {
            w.WriteByte(Count);
            for (int i = 0; i < Count; i++) { w.WriteByte(Ids[i]); w.WriteUShort(Rtt[i]); w.WriteByte(Loss[i]); }
        }

        public void Read(BitReader r)
        {
            Count = r.ReadByte();
            if (Count > NetConst.MaxPlayers) { Count = 0; r.ReadBytes(-1); return; } // flags Overflow
            Ids = new byte[Count]; Rtt = new ushort[Count]; Loss = new byte[Count];
            for (int i = 0; i < Count; i++) { Ids[i] = r.ReadByte(); Rtt[i] = r.ReadUShort(); Loss[i] = r.ReadByte(); }
        }
    }

    /// <summary>Either direction: orderly leave. Host sending it means the session is over.</summary>
    [NetMessage(CoreIds.Goodbye)]
    public struct GoodbyeMsg : INetMessage
    {
        public string Reason;
        public void Write(BitWriter w) => w.WriteString(Reason, 128);
        public void Read(BitReader r) => Reason = r.ReadString(128);
    }
}
