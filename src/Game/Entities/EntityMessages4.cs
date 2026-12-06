using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{

    [NetMessage(MsgIds.EntitiesBase + 42, RateLimit = 20)]
    public struct RoachKillRequestMsg : INetMessage
    {
        public NetId Id;
        public string Type;
        public void Write(BitWriter w) { w.WriteNetId(Id); w.WriteString(Type ?? "", 32); }
        public void Read(BitReader r) { Id = r.ReadNetId(); Type = r.ReadString(32); }
    }

    [NetMessage(MsgIds.EntitiesBase + 43, RateLimit = 60)]
    public struct RoachDeathFxMsg : INetMessage
    {
        public NetId Id;
        public ushort Level;
        public Vector3 LocalPos;
        public string Prefab;
        public void Write(BitWriter w) { w.WriteNetId(Id); w.WriteVarUInt(Level); w.WritePos(LocalPos); w.WriteString(Prefab ?? "", 96); }
        public void Read(BitReader r) { Id = r.ReadNetId(); Level = (ushort)r.ReadVarUInt(); LocalPos = r.ReadPos(); Prefab = r.ReadString(96); }
    }

    [NetMessage(MsgIds.EntitiesBase + 44, RateLimit = 10)]
    public struct MotherAngerMsg : INetMessage
    {
        public NetId Id;
        public bool Crush;
        public byte Offender;
        public void Write(BitWriter w) { w.WriteNetId(Id); w.WriteBool(Crush); w.WriteByte(Offender); }
        public void Read(BitReader r) { Id = r.ReadNetId(); Crush = r.ReadBool(); Offender = r.ReadByte(); }
    }

    [NetMessage(MsgIds.EntitiesBase + 45, RateLimit = 30)]
    public struct ItemDropLayerMsg : INetMessage
    {
        public NetId Id;
        public byte Layer;
        public void Write(BitWriter w) { w.WriteNetId(Id); w.WriteByte(Layer); }
        public void Read(BitReader r) { Id = r.ReadNetId(); Layer = r.ReadByte(); }
    }
}
