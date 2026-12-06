using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{

    [NetMessage(MsgIds.EntitiesBase + 34, RateLimit = 240)]
    public struct ProjectilePoseMsg : INetMessage
    {
        public uint Seq;
        public double Time;
        public ushort Level;
        public Vector3 LocalPos;
        public Quaternion LocalRot;
        public void Write(BitWriter w)
        {
            w.WriteVarUInt(Seq); w.WriteDouble(Time); w.WriteVarUInt(Level); w.WritePos(LocalPos); w.WriteRotation(LocalRot);
        }
        public void Read(BitReader r)
        {
            Seq = r.ReadVarUInt(); Time = r.ReadDouble(); Level = (ushort)r.ReadVarUInt(); LocalPos = r.ReadPos(); LocalRot = r.ReadRotation();
        }
    }

    [NetMessage(MsgIds.EntitiesBase + 35, RateLimit = 120)]
    public struct ProjectileEndMsg : INetMessage
    {
        public uint Seq;
        public void Write(BitWriter w) { w.WriteVarUInt(Seq); }
        public void Read(BitReader r) { Seq = r.ReadVarUInt(); }
    }

    [NetMessage(MsgIds.EntitiesBase + 37, RateLimit = 30)]
    public struct VentVictimMsg : INetMessage
    {
        public NetId Id;
        public bool Hanging;
        public void Write(BitWriter w) { w.WriteNetId(Id); w.WriteBool(Hanging); }
        public void Read(BitReader r) { Id = r.ReadNetId(); Hanging = r.ReadBool(); }
    }

    [NetMessage(MsgIds.EntitiesBase + 39, RateLimit = 10)]
    public struct GantryBatteryMsg : INetMessage
    {
        public NetId Id;
        public void Write(BitWriter w) { w.WriteNetId(Id); }
        public void Read(BitReader r) { Id = r.ReadNetId(); }
    }

    [NetMessage(MsgIds.EntitiesBase + 40, RateLimit = 20)]
    public struct EntityTakenMsg : INetMessage
    {
        public NetId Id;
        public void Write(BitWriter w) { w.WriteNetId(Id); }
        public void Read(BitReader r) { Id = r.ReadNetId(); }
    }

    [NetMessage(MsgIds.EntitiesBase + 38, RateLimit = 10)]
    public struct VentReleaseMsg : INetMessage
    {
        public NetId Id;
        public void Write(BitWriter w) { w.WriteNetId(Id); }
        public void Read(BitReader r) { Id = r.ReadNetId(); }
    }

    [NetMessage(MsgIds.EntitiesBase + 36, RateLimit = 60)]
    public struct TurretCarryMsg : INetMessage
    {
        public const byte FlagFinal = 1, FlagHeld = 2;
        public NetId Id;
        public byte Flags;
        public ushort Level;
        public Vector3 LocalPos;
        public Quaternion LocalRot;
        public Vector3 LocalVel, LocalAngVel;
        public void Write(BitWriter w)
        {
            w.WriteNetId(Id); w.WriteByte(Flags); w.WriteVarUInt(Level); w.WritePos(LocalPos); w.WriteRotation(LocalRot);
            w.WriteHalfVector3(LocalVel); w.WriteHalfVector3(LocalAngVel);
        }
        public void Read(BitReader r)
        {
            Id = r.ReadNetId(); Flags = r.ReadByte(); Level = (ushort)r.ReadVarUInt(); LocalPos = r.ReadPos(); LocalRot = r.ReadRotation();
            LocalVel = r.ReadHalfVector3(); LocalAngVel = r.ReadHalfVector3();
        }
    }
}
