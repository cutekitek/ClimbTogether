using UnityEngine;

namespace ClimbTogether.Networking
{
    internal static class ReplLimits
    {
        public const int MaxSnapshotBody = NetConst.MaxUnreliablePayload - 32;
        public const int MaxStateBytes = 16 * 1024;
        public const int MaxExtraBytes = 4 * 1024;
        public const int MaxBatchBody = 16 * 1024;
        public const int BatchFlushAt = 12 * 1024;
        public const int MaxChunk = Chunker.DefaultChunkSize;
        public const int MaxNeedStateIds = 256;
    }

    [NetMessage(MsgIds.ReplBase + 0, RateLimit = 300)]
    internal struct ReplSnapshot : INetMessage
    {
        public ushort Seq; public double Time; public byte[] Body;
        public void Write(BitWriter w) { w.WriteUShort(Seq); w.WriteDouble(Time); w.WriteBlob(Body); }
        public void Read(BitReader r) { Seq = r.ReadUShort(); Time = r.ReadDouble(); Body = r.ReadBlob(ReplLimits.MaxSnapshotBody); }
    }

    [NetMessage(MsgIds.ReplBase + 1, RateLimit = 300)]
    internal struct ReplAck : INetMessage
    {
        public ushort Latest; public uint Mask;
        public void Write(BitWriter w) { w.WriteUShort(Latest); w.WriteUInt(Mask); }
        public void Read(BitReader r) { Latest = r.ReadUShort(); Mask = r.ReadUInt(); }
    }

    [NetMessage(MsgIds.ReplBase + 2, RateLimit = 600)]
    internal struct ReplReliableState : INetMessage
    {
        public NetId Id; public ushort Epoch; public double Time; public byte[] Data;
        public void Write(BitWriter w) { Id.Write(w); w.WriteVarUInt(Epoch); w.WriteDouble(Time); w.WriteBlob(Data); }
        public void Read(BitReader r) { Id = NetId.Read(r); Epoch = (ushort)r.ReadVarUInt(); Time = r.ReadDouble(); Data = r.ReadBlob(ReplLimits.MaxStateBytes); }
    }

    [NetMessage(MsgIds.ReplBase + 3, HostOnly = true)]
    internal struct ReplAuthority : INetMessage
    {
        public NetId Id; public byte Peer; public ushort Epoch;
        public void Write(BitWriter w) { Id.Write(w); w.WriteByte(Peer); w.WriteVarUInt(Epoch); }
        public void Read(BitReader r) { Id = NetId.Read(r); Peer = r.ReadByte(); Epoch = (ushort)r.ReadVarUInt(); }
    }

    [NetMessage(MsgIds.ReplBase + 4, RateLimit = 60)]
    internal struct ReplAuthorityRequest : INetMessage
    {
        public NetId Id; public ushort Epoch;
        public void Write(BitWriter w) { Id.Write(w); w.WriteVarUInt(Epoch); }
        public void Read(BitReader r) { Id = NetId.Read(r); Epoch = (ushort)r.ReadVarUInt(); }
    }

    [NetMessage(MsgIds.ReplBase + 5, RateLimit = 60)]
    internal struct ReplAuthorityRelease : INetMessage
    {
        public NetId Id; public ushort Epoch; public double Time; public byte[] FinalState;
        public void Write(BitWriter w) { Id.Write(w); w.WriteVarUInt(Epoch); w.WriteDouble(Time); w.WriteBlob(FinalState); }
        public void Read(BitReader r) { Id = NetId.Read(r); Epoch = (ushort)r.ReadVarUInt(); Time = r.ReadDouble(); FinalState = r.ReadBlob(ReplLimits.MaxStateBytes); }
    }

    [NetMessage(MsgIds.ReplBase + 6, RateLimit = 120)]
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

    [NetMessage(MsgIds.ReplBase + 7, RateLimit = 120)]
    internal struct ReplDespawn : INetMessage
    {
        public NetId Id;
        public void Write(BitWriter w) => Id.Write(w);
        public void Read(BitReader r) => Id = NetId.Read(r);
    }

    [NetMessage(MsgIds.ReplBase + 8, RateLimit = 30)]
    internal struct ReplSpawnRequest : INetMessage
    {
        public ushort Kind; public ushort Level; public Vector3 LocalPos; public Quaternion Rot; public byte[] Extra;
        public void Write(BitWriter w) { w.WriteVarUInt(Kind); w.WriteVarUInt(Level); w.WritePos(LocalPos); w.WriteRotation(Rot); w.WriteBlob(Extra); }
        public void Read(BitReader r) { Kind = (ushort)r.ReadVarUInt(); Level = (ushort)r.ReadVarUInt(); LocalPos = r.ReadPos(); Rot = r.ReadRotation(); Extra = r.ReadBlob(ReplLimits.MaxExtraBytes); }
    }

    [NetMessage(MsgIds.ReplBase + 9, HostOnly = true)]
    internal struct ReplJoinChunk : INetMessage
    {
        public uint Transfer; public ushort Index; public ushort Count; public byte[] Data;
        public void Write(BitWriter w) { w.WriteVarUInt(Transfer); w.WriteVarUInt(Index); w.WriteVarUInt(Count); w.WriteBlob(Data); }
        public void Read(BitReader r) { Transfer = r.ReadVarUInt(); Index = (ushort)r.ReadVarUInt(); Count = (ushort)r.ReadVarUInt(); Data = r.ReadBlob(ReplLimits.MaxChunk); }
    }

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
            if (n > ReplLimits.MaxNeedStateIds) { r.MarkOverflow(); Ids = System.Array.Empty<NetId>(); return; }
            Ids = new NetId[n];
            for (int i = 0; i < n; i++) Ids[i] = NetId.Read(r);
        }
    }
}
