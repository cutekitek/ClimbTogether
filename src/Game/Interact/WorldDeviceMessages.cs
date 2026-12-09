using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{

    public enum WorldStateKind : byte
    {
        Electrifier = 0,
        Lamp = 1,
        Radio = 2,
        Lockout = 3,
        TrapDead = 4,
        Fissure = 5,
        PrinterCrafts = 6,
        Door = 7,
        Hatch = 8,
        Lift = 9,
        Breakable = 10,
        ButtonPresses = 11,
        LeverAngle = 12,
        HoldFinished = 13,
        ZoneFires = 14,
    }

    public struct WorldStateEntry
    {
        public NetId Id; public WorldStateKind Kind; public int Value;
    }

    [NetMessage(MsgIds.InteractBase + 53, HostOnly = true)]
    public struct WorldStateBatch : INetMessage
    {
        public const int MaxEntries = 2048;
        public WorldStateEntry[] Entries;
        public void Write(BitWriter w)
        {
            int n = Entries == null ? 0 : Entries.Length;
            w.WriteVarUInt((uint)n);
            for (int i = 0; i < n; i++) { Entries[i].Id.Write(w); w.WriteByte((byte)Entries[i].Kind); w.WriteVarInt(Entries[i].Value); }
        }
        public void Read(BitReader r)
        {
            uint n = r.ReadVarUInt();
            if (n > MaxEntries) { r.MarkOverflow(); Entries = new WorldStateEntry[0]; return; }
            Entries = new WorldStateEntry[n];
            for (int i = 0; i < n && !r.Overflow; i++)
                Entries[i] = new WorldStateEntry { Id = NetId.Read(r), Kind = (WorldStateKind)r.ReadByte(), Value = r.ReadVarInt() };
        }
    }

    [NetMessage(MsgIds.InteractBase + 54, RateLimit = 20)]
    public struct RopeHold : INetMessage
    {
        public NetId Id; public byte Owner; public uint Seq; public bool Held; public byte Peer;
        public void Write(BitWriter w) { Id.Write(w); w.WriteByte(Owner); w.WriteVarUInt(Seq); w.WriteBool(Held); w.WriteByte(Peer); }
        public void Read(BitReader r) { Id = NetId.Read(r); Owner = r.ReadByte(); Seq = r.ReadVarUInt(); Held = r.ReadBool(); Peer = r.ReadByte(); }
    }

    [NetMessage(MsgIds.InteractBase + 55, RateLimit = 40)]
    public struct RopeSample : INetMessage
    {
        public NetId Id; public byte Owner; public uint Seq; public Vector3 LocalPos; public Vector3 Vel;
        public void Write(BitWriter w) { Id.Write(w); w.WriteByte(Owner); w.WriteVarUInt(Seq); w.WriteVector3(LocalPos); w.WriteHalfVector3(Vel); }
        public void Read(BitReader r) { Id = NetId.Read(r); Owner = r.ReadByte(); Seq = r.ReadVarUInt(); LocalPos = r.ReadVector3(); Vel = r.ReadHalfVector3(); }
    }

    public enum TrapEventKind : byte { Grab = 0, Release = 1, Hit = 2, Kill = 3, Deny = 4 }

    [NetMessage(MsgIds.InteractBase + 56, RateLimit = 30)]
    public struct TrapEvent : INetMessage
    {
        public NetId Id; public TrapEventKind Kind; public byte Peer; public float Amount; public string Type;
        public void Write(BitWriter w) { Id.Write(w); w.WriteByte((byte)Kind); w.WriteByte(Peer); w.WriteFloat(Amount); w.WriteString(Type ?? "", 48); }
        public void Read(BitReader r) { Id = NetId.Read(r); Kind = (TrapEventKind)r.ReadByte(); Peer = r.ReadByte(); Amount = r.ReadFloat(); Type = r.ReadString(48); }
    }

    public enum FissureEventKind : byte { Peek = 0, Open = 1, Used = 2 }

    [NetMessage(MsgIds.InteractBase + 57, RateLimit = 10)]
    public struct FissureEvent : INetMessage
    {
        public NetId Id; public FissureEventKind Kind; public byte Peer;
        public void Write(BitWriter w) { Id.Write(w); w.WriteByte((byte)Kind); w.WriteByte(Peer); }
        public void Read(BitReader r) { Id = NetId.Read(r); Kind = (FissureEventKind)r.ReadByte(); Peer = r.ReadByte(); }
    }

    [NetMessage(MsgIds.InteractBase + 58, RateLimit = 10)]
    public struct ComputerEvent : INetMessage
    {
        public NetId Id; public string EventName;
        public void Write(BitWriter w) { Id.Write(w); w.WriteString(EventName ?? "", 48); }
        public void Read(BitReader r) { Id = NetId.Read(r); EventName = r.ReadString(48); }
    }

    [NetMessage(MsgIds.InteractBase + 59, RateLimit = 10)]
    public struct PrinterPrint : INetMessage
    {
        public NetId Id; public int Recipe; public int Item;
        public void Write(BitWriter w) { Id.Write(w); w.WriteVarInt(Recipe); w.WriteVarInt(Item); }
        public void Read(BitReader r) { Id = NetId.Read(r); Recipe = r.ReadVarInt(); Item = r.ReadVarInt(); }
    }
}
