using UnityEngine;

namespace ClimbTogether.Networking
{
    /// <summary>Size caps for replication messages (everything read from the network is bounded).</summary>
    internal static class ReplLimits
    {
        /// <summary>Snapshot body cap: unreliable payload minus seq/time/blob-length/message header.</summary>
        public const int MaxSnapshotBody = NetConst.MaxUnreliablePayload - 32;
        public const int MaxStateBytes = 16 * 1024;
        public const int MaxExtraBytes = 4 * 1024;
        public const int MaxBatchBody = 16 * 1024;
        public const int BatchFlushAt = 12 * 1024;
        public const int MaxChunk = Chunker.DefaultChunkSize;
        public const int MaxNeedStateIds = 256;
    }

    /// <summary>Unreliable batch of object states. Body = entries { id, epoch, timeOffsetMs, len, bytes }.</summary>
    [NetMessage(MsgIds.ReplBase + 0, RateLimit = 300)]
    internal struct ReplSnapshot : INetMessage
    {
        public ushort Seq; public double Time; public byte[] Body;
        public void Write(BitWriter w) { w.WriteUShort(Seq); w.WriteDouble(Time); w.WriteBlob(Body); }
        public void Read(BitReader r) { Seq = r.ReadUShort(); Time = r.ReadDouble(); Body = r.ReadBlob(ReplLimits.MaxSnapshotBody); }
    }

    /// <summary>Ack of received snapshots: newest sequence + 32-bit history.</summary>
    [NetMessage(MsgIds.ReplBase + 1, RateLimit = 300)]
    internal struct ReplAck : INetMessage
    {
        public ushort Latest; public uint Mask;
        public void Write(BitWriter w) { w.WriteUShort(Latest); w.WriteUInt(Mask); }
        public void Read(BitReader r) { Latest = r.ReadUShort(); Mask = r.ReadUInt(); }
    }

    /// <summary>State of a ReliableState object (sent on change), also used for oversized states and resends.</summary>
    [NetMessage(MsgIds.ReplBase + 2)] // no limit: the host sends bursts at join
    internal struct ReplReliableState : INetMessage
    {
        public NetId Id; public ushort Epoch; public double Time; public byte[] Data;
        public void Write(BitWriter w) { Id.Write(w); w.WriteVarUInt(Epoch); w.WriteDouble(Time); w.WriteBlob(Data); }
        public void Read(BitReader r) { Id = NetId.Read(r); Epoch = (ushort)r.ReadVarUInt(); Time = r.ReadDouble(); Data = r.ReadBlob(ReplLimits.MaxStateBytes); }
    }

    /// <summary>Host в†’ all: authority of <see cref="Id"/> moved to <see cref="Peer"/> under <see cref="Epoch"/>.</summary>
    [NetMessage(MsgIds.ReplBase + 3, HostOnly = true)]
    internal struct ReplAuthority : INetMessage
    {
        public NetId Id; public byte Peer; public ushort Epoch;
        public void Write(BitWriter w) { Id.Write(w); w.WriteByte(Peer); w.WriteVarUInt(Epoch); }
        public void Read(BitReader r) { Id = NetId.Read(r); Peer = r.ReadByte(); Epoch = (ushort)r.ReadVarUInt(); }
    }

    /// <summary>Client в†’ host: may I simulate this object? (Epoch = the client's view; stale requests are ignored.)</summary>
    [NetMessage(MsgIds.ReplBase + 4, RateLimit = 60)]
    internal struct ReplAuthorityRequest : INetMessage
    {
        public NetId Id; public ushort Epoch;
        public void Write(BitWriter w) { Id.Write(w); w.WriteVarUInt(Epoch); }
        public void Read(BitReader r) { Id = NetId.Read(r); Epoch = (ushort)r.ReadVarUInt(); }
    }

    /// <summary>Client в†’ host: give authority back, with the final state so the host continues from it.</summary>
    [NetMessage(MsgIds.ReplBase + 5, RateLimit = 60)]
    internal struct ReplAuthorityRelease : INetMessage
    {
        public NetId Id; public ushort Epoch; public double Time; public byte[] FinalState;
        public void Write(BitWriter w) { Id.Write(w); w.WriteVarUInt(Epoch); w.WriteDouble(Time); w.WriteBlob(FinalState); }
        public void Read(BitReader r) { Id = NetId.Read(r); Epoch = (ushort)r.ReadVarUInt(); Time = r.ReadDouble(); FinalState = r.ReadBlob(ReplLimits.MaxStateBytes); }
    }

    /// <summary>A dynamic object was spawned (also used for join replay).</summary>
    [NetMessage(MsgIds.ReplBase + 6)] // no limit: join replay
    internal struct ReplSpawn : INetMessage
    {
        public NetId Id; public ushort Kind; public ushort Level; public Vector3 LocalPos; public Quaternion Rot;
        public byte Authority; public ushort Epoch; public byte[] Extra;
        public void Write(BitWriter w)
        {
            Id.Write(w); w.WriteVarUInt(Kind); w.WriteVarUInt(Level); w.WritePos(LocalPos); w.WriteRotation(Rot);
            w.WriteByte(Authority); w.WriteVarUInt(Epoch); w.WriteBlob(Extra);
        }
        public void Read(BitReader r)
        {
            Id = NetId.Read(r); Kind = (ushort)r.ReadVarUInt(); Level = (ushort)r.ReadVarUInt(); LocalPos = r.ReadPos(); Rot = r.ReadRotation();
            Authority = r.ReadByte(); Epoch = (ushort)r.ReadVarUInt(); Extra = r.ReadBlob(ReplLimits.MaxExtraBytes);
        }
        public SpawnInfo Info => new SpawnInfo { Id = Id, Kind = Kind, Level = Level, LocalPosition = LocalPos, Rotation = Rot, Authority = Authority };
    }

    [NetMessage(MsgIds.ReplBase + 7)] // no limit: level unloads despawn in bursts
    internal struct ReplDespawn : INetMessage
    {
        public NetId Id;
        public void Write(BitWriter w) => Id.Write(w);
        public void Read(BitReader r) => Id = NetId.Read(r);
    }

    /// <summary>Client в†’ host: please spawn this (host runs the factory, then announces).</summary>
    [NetMessage(MsgIds.ReplBase + 8, RateLimit = 30)]
    internal struct ReplSpawnRequest : INetMessage
    {
        public ushort Kind; public ushort Level; public Vector3 LocalPos; public Quaternion Rot; public byte[] Extra;
        public void Write(BitWriter w) { w.WriteVarUInt(Kind); w.WriteVarUInt(Level); w.WritePos(LocalPos); w.WriteRotation(Rot); w.WriteBlob(Extra); }
        public void Read(BitReader r) { Kind = (ushort)r.ReadVarUInt(); Level = (ushort)r.ReadVarUInt(); LocalPos = r.ReadPos(); Rot = r.ReadRotation(); Extra = r.ReadBlob(ReplLimits.MaxExtraBytes); }
    }

    /// <summary>Host в†’ joiner: one chunk of the provider stream.</summary>
    [NetMessage(MsgIds.ReplBase + 9, HostOnly = true)]
    internal struct ReplJoinChunk : INetMessage
    {
        public uint Transfer; public ushort Index; public ushort Count; public byte[] Data;
        public void Write(BitWriter w) { w.WriteVarUInt(Transfer); w.WriteVarUInt(Index); w.WriteVarUInt(Count); w.WriteBlob(Data); }
        public void Read(BitReader r) { Transfer = r.ReadVarUInt(); Index = (ushort)r.ReadVarUInt(); Count = (ushort)r.ReadVarUInt(); Data = r.ReadBlob(ReplLimits.MaxChunk); }
    }

    /// <summary>Host в†’ joiner: full states. Body = entries { id, authority, epoch, timeOffsetMs, blob }.</summary>
    [NetMessage(MsgIds.ReplBase + 10, HostOnly = true)]
    internal struct ReplStateBatch : INetMessage
    {
        public double Time; public byte[] Body;
        public void Write(BitWriter w) { w.WriteDouble(Time); w.WriteBlob(Body); }
        public void Read(BitReader r) { Time = r.ReadDouble(); Body = r.ReadBlob(ReplLimits.MaxBatchBody); }
    }

    [NetMessage(MsgIds.ReplBase + 11, HostOnly = true)]
    internal struct ReplJoinDone : INetMessage
    {
        public uint Transfer; public uint Spawns; public uint States;
        public void Write(BitWriter w) { w.WriteVarUInt(Transfer); w.WriteVarUInt(Spawns); w.WriteVarUInt(States); }
        public void Read(BitReader r) { Transfer = r.ReadVarUInt(); Spawns = r.ReadVarUInt(); States = r.ReadVarUInt(); }
    }

    /// <summary>
    /// "I registered these objects but hold no state for them": the receiver forgets its baseline towards the sender
    /// (or resends the reliable state). Client в†’ host (host is the hub) and host в†’ owning client.
    /// </summary>
    [NetMessage(MsgIds.ReplBase + 12, RateLimit = 240)]
    internal struct ReplNeedState : INetMessage
    {
        public NetId[] Ids;
        public void Write(BitWriter w)
        {
            int n = Ids == null ? 0 : System.Math.Min(Ids.Length, ReplLimits.MaxNeedStateIds);
            w.WriteVarUInt((uint)n);
            for (int i = 0; i < n; i++) Ids[i].Write(w);
        }
        public void Read(BitReader r)
        {
            uint n = r.ReadVarUInt();
            if (n > ReplLimits.MaxNeedStateIds) { Ids = System.Array.Empty<NetId>(); return; } // bogus: ignored by the handler
            Ids = new NetId[n];
            for (int i = 0; i < n; i++) Ids[i] = NetId.Read(r);
        }
    }
}
