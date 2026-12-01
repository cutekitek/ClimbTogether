using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    // ---------------- world devices (53..60) ----------------

    /// <summary>Kinds of host-authoritative device state carried by <see cref="WorldStates"/>.</summary>
    public enum WorldStateKind : byte
    {
        Electrifier = 0,   // value: 1 active / 0 inactive
        Lamp = 1,          // value: fadeTarget * 1000
        Radio = 2,         // value: -1 stopped, else track index + 1 (0 = playing, no station track)
        Lockout = 3,       // value: 1 cleared
        TrapDead = 4,      // value: 1 dead
        Fissure = 5,       // value: ENV_WarpFissure.FissureState (1 peeked, 2 open)
        PrinterCrafts = 6, // value: ENV_ItemPrinter.curCrafts
        Door = 7,          // value: bit0 open, bit1 locked (UT_Door)
        Hatch = 8,         // UT_SimpleAnimatorController door-like bool: (Animator.StringToHash(name) & ~1) | value; seal CL_Button: 1 sealed (Hatches)
        Lift = 9,          // UT_PathMover lift progress: segment index | active<<8 | forward<<9 | (lerp*1000)<<10 (Lifts)
        Breakable = 10,    // static UT_Damage: 1 destroyed (Breakables)
        ButtonPresses = 11, // static CL_Button: presses the host ran and relayed (InteractReplay replays the missing ones)
        LeverAngle = 12,   // static CL_HoldLever at rest: angle in whole degrees (InteractReplay)
        HoldFinished = 13, // static CL_HoldButton: 1 finished (InteractReplay)
        ZoneFires = 14,    // gated door zone: chain runs, enter | exit << 12 (Doors, caught up by InteractReplay)
    }

    public struct WorldStateEntry
    {
        public NetId Id; public WorldStateKind Kind; public int Value;
    }

    /// <summary>Host → clients: batch of device states (live changes, level requests, join).</summary>
    [NetMessage(MsgIds.InteractBase + 53, HostOnly = true)]
    public struct WorldStateBatch : INetMessage
    {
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
            if (n > 2048) { Entries = new WorldStateEntry[0]; return; }
            Entries = new WorldStateEntry[n];
            for (int i = 0; i < n && !r.Overflow; i++)
                Entries[i] = new WorldStateEntry { Id = NetId.Read(r), Kind = (WorldStateKind)r.ReadByte(), Value = r.ReadVarInt() };
        }
    }

    /// <summary>Rope grabbed (Held) / let go. Client → host; host → others with the holding <see cref="Peer"/>
    /// (NetConst.InvalidPeer = nobody holds it any more).</summary>
    [NetMessage(MsgIds.InteractBase + 54, RateLimit = 20)]
    public struct RopeHold : INetMessage
    {
        public NetId Id; public bool Held; public byte Peer;
        public void Write(BitWriter w) { Id.Write(w); w.WriteBool(Held); w.WriteByte(Peer); }
        public void Read(BitReader r) { Id = NetId.Read(r); Held = r.ReadBool(); Peer = r.ReadByte(); }
    }

    /// <summary>Rope end weight (target rigidbody) pose relative to the rope root, streamed by the holder ~15 Hz.</summary>
    [NetMessage(MsgIds.InteractBase + 55, RateLimit = 40)]
    public struct RopeSample : INetMessage
    {
        public NetId Id; public Vector3 LocalPos; public Vector3 Vel;
        public void Write(BitWriter w) { Id.Write(w); w.WriteVector3(LocalPos); w.WriteHalfVector3(Vel); }
        public void Read(BitReader r) { Id = NetId.Read(r); LocalPos = r.ReadVector3(); Vel = r.ReadHalfVector3(); }
    }

    public enum TrapEventKind : byte { Grab = 0, Release = 1, Hit = 2, Kill = 3, Deny = 4 }

    /// <summary>Bear trap event. Client → host (validated, applied, relayed), host → others.
    /// <see cref="Peer"/>: the grabbed player (NetConst.InvalidPeer = a host-simulated entity).</summary>
    [NetMessage(MsgIds.InteractBase + 56, RateLimit = 30)]
    public struct TrapEvent : INetMessage
    {
        public NetId Id; public TrapEventKind Kind; public byte Peer; public float Amount; public string Type;
        public void Write(BitWriter w) { Id.Write(w); w.WriteByte((byte)Kind); w.WriteByte(Peer); w.WriteFloat(Amount); w.WriteString(Type ?? "", 48); }
        public void Read(BitReader r) { Id = NetId.Read(r); Kind = (TrapEventKind)r.ReadByte(); Peer = r.ReadByte(); Amount = r.ReadFloat(); Type = r.ReadString(48); }
    }

    public enum FissureEventKind : byte { Peek = 0, Open = 1, Used = 2 }

    /// <summary>Warp fissure: client → host report (peek/open are monotonic), host → others; Used names the peer.</summary>
    [NetMessage(MsgIds.InteractBase + 57, RateLimit = 10)]
    public struct FissureEvent : INetMessage
    {
        public NetId Id; public FissureEventKind Kind; public byte Peer;
        public void Write(BitWriter w) { Id.Write(w); w.WriteByte((byte)Kind); w.WriteByte(Peer); }
        public void Read(BitReader r) { Id = NetId.Read(r); Kind = (FissureEventKind)r.ReadByte(); Peer = r.ReadByte(); }
    }

    /// <summary>A computer app played a world event on its OS_Computer_Interface event controller (e.g. "unlock").
    /// Client → host (validated, applied, relayed), host → others.</summary>
    [NetMessage(MsgIds.InteractBase + 58, RateLimit = 10)]
    public struct ComputerEvent : INetMessage
    {
        public NetId Id; public string EventName;
        public void Write(BitWriter w) { Id.Write(w); w.WriteString(EventName ?? "", 48); }
        public void Read(BitReader r) { Id = NetId.Read(r); EventName = r.ReadString(48); }
    }

    /// <summary>Client → host: print item <see cref="Item"/> of recipe <see cref="Recipe"/> at item printer <see cref="Id"/>
    /// (the client already paid through the roach pool; Item 0 also consumes one craft).</summary>
    [NetMessage(MsgIds.InteractBase + 59, RateLimit = 10)]
    public struct PrinterPrint : INetMessage
    {
        public NetId Id; public int Recipe; public int Item;
        public void Write(BitWriter w) { Id.Write(w); w.WriteVarInt(Recipe); w.WriteVarInt(Item); }
        public void Read(BitReader r) { Id = NetId.Read(r); Recipe = r.ReadVarInt(); Item = r.ReadVarInt(); }
    }
}
