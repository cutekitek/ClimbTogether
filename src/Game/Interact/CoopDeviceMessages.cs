using System;
using ClimbTogether.Networking;

namespace ClimbTogether.Game.Interact
{

    [NetMessage(MsgIds.InteractBase + 24, RateLimit = 30)]
    public struct ZoneReport : INetMessage
    {
        public NetId Id; public bool Enter;
        public void Write(BitWriter w) { Id.Write(w); w.WriteBool(Enter); }
        public void Read(BitReader r) { Id = NetId.Read(r); Enter = r.ReadBool(); }
    }

    [NetMessage(MsgIds.InteractBase + 25, HostOnly = true)]
    public struct ZoneFired : INetMessage
    {
        public NetId Id; public bool Exit;
        public void Write(BitWriter w) { Id.Write(w); w.WriteBool(Exit); }
        public void Read(BitReader r) { Id = NetId.Read(r); Exit = r.ReadBool(); }
    }

    [NetMessage(MsgIds.InteractBase + 26, RateLimit = 20)]
    public struct DoorRequest : INetMessage
    {
        public NetId Id; public bool Trigger;
        public void Write(BitWriter w) { Id.Write(w); w.WriteBool(Trigger); }
        public void Read(BitReader r) { Id = NetId.Read(r); Trigger = r.ReadBool(); }
    }

    public enum MachineFxKind : byte
    {
        RecyclerRecycle = 0,
        RecyclerCash = 1,
        BarterSuccess = 2,
        BarterFailure = 3,
        VendApprove = 4,
        VendDeny = 5,
        VendBroken = 6,
    }

    [NetMessage(MsgIds.InteractBase + 27, HostOnly = true)]
    public struct MachineFx : INetMessage
    {
        public NetId Id; public MachineFxKind Kind; public int Arg;
        public void Write(BitWriter w) { Id.Write(w); w.WriteByte((byte)Kind); w.WriteVarInt(Arg); }
        public void Read(BitReader r) { Id = NetId.Read(r); Kind = (MachineFxKind)r.ReadByte(); Arg = r.ReadVarInt(); }
    }

    public struct StockEntry
    {
        public NetId Slot;
        public NetId Item;
        public string Prefab;
        public string Json;
    }

    [NetMessage(MsgIds.InteractBase + 28, HostOnly = true)]
    public struct BazaarStock : INetMessage
    {
        public const int MaxEntries = 256;
        public StockEntry[] Entries;
        public void Write(BitWriter w)
        {
            int n = Entries == null ? 0 : Math.Min(Entries.Length, MaxEntries);
            w.WriteVarUInt((uint)n);
            for (int i = 0; i < n; i++)
            {
                Entries[i].Slot.Write(w); Entries[i].Item.Write(w);
                w.WriteString(Entries[i].Prefab ?? "", 128);
                w.WriteJson(Entries[i].Json);
            }
        }
        public void Read(BitReader r)
        {
            uint n = r.ReadVarUInt();
            if (n > MaxEntries) { r.MarkOverflow(); Entries = new StockEntry[0]; return; }
            Entries = new StockEntry[n];
            for (int i = 0; i < n && !r.Overflow; i++)
                Entries[i] = new StockEntry { Slot = NetId.Read(r), Item = NetId.Read(r), Prefab = r.ReadString(128), Json = r.ReadJson(16 * 1024) };
        }
    }
}
