using System;
using ClimbTogether.Networking;

namespace ClimbTogether.Game.Interact
{
    // ---------------- doors / gated trigger zones, machine effects, bazaar stock (24..29) ----------------

    /// <summary>Client → host: the sender's own player entered (Enter) or left a gated trigger zone.</summary>
    [NetMessage(MsgIds.InteractBase + 24, RateLimit = 30)]
    public struct ZoneReport : INetMessage
    {
        public NetId Id; public bool Enter;
        public void Write(BitWriter w) { Id.Write(w); w.WriteBool(Enter); }
        public void Read(BitReader r) { Id = NetId.Read(r); Enter = r.ReadBool(); }
    }

    /// <summary>Host → others: a gated zone fired its onEnter (Exit = false) or onExit (Exit = true) chain.</summary>
    [NetMessage(MsgIds.InteractBase + 25, HostOnly = true)]
    public struct ZoneFired : INetMessage
    {
        public NetId Id; public bool Exit;
        public void Write(BitWriter w) { Id.Write(w); w.WriteBool(Exit); }
        public void Read(BitReader r) { Id = NetId.Read(r); Exit = r.ReadBool(); }
    }

    /// <summary>Client → host: a local (non-replicated) chain opened door <see cref="Id"/> here; open it for everyone.
    /// <see cref="Trigger"/>: the chain came from the sender's own player trigger (proximity door).</summary>
    [NetMessage(MsgIds.InteractBase + 26, RateLimit = 20)]
    public struct DoorRequest : INetMessage
    {
        public NetId Id; public bool Trigger;
        public void Write(BitWriter w) { Id.Write(w); w.WriteBool(Trigger); }
        public void Read(BitReader r) { Id = NetId.Read(r); Trigger = r.ReadBool(); }
    }

    public enum MachineFxKind : byte
    {
        RecyclerRecycle = 0,   // Arg: -1 = recycleEvent (item recycled / entity damaged), i = recycleEvents[i] (tag-specific)
        RecyclerCash = 1,
        BarterSuccess = 2,
        BarterFailure = 3,
        VendApprove = 4,
        VendDeny = 5,
        VendBroken = 6,
    }

    /// <summary>Host → others: a host-simulated machine played an effect event (visuals/sounds only on receivers).</summary>
    [NetMessage(MsgIds.InteractBase + 27, HostOnly = true)]
    public struct MachineFx : INetMessage
    {
        public NetId Id; public MachineFxKind Kind; public int Arg;
        public void Write(BitWriter w) { Id.Write(w); w.WriteByte((byte)Kind); w.WriteVarInt(Arg); }
        public void Read(BitReader r) { Id = NetId.Read(r); Kind = (MachineFxKind)r.ReadByte(); Arg = r.ReadVarInt(); }
    }

    /// <summary>One item for sale at a bazaar (roach trader) spawn location.</summary>
    public struct StockEntry
    {
        /// <summary>Static id of the trader's spawn-location transform.</summary>
        public NetId Slot;
        /// <summary>Dynamic id the host registered the sale item under.</summary>
        public NetId Item;
        public string Prefab;
        /// <summary>Item save json (tags incl. "unpurchased", worth = price).</summary>
        public string Json;
    }

    /// <summary>Host → clients: items for sale at bazaar slots (live, level requests, join).</summary>
    [NetMessage(MsgIds.InteractBase + 28, HostOnly = true)]
    public struct BazaarStock : INetMessage
    {
        public StockEntry[] Entries;
        public void Write(BitWriter w)
        {
            int n = Entries == null ? 0 : Math.Min(Entries.Length, 256);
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
            if (n > 256) { Entries = new StockEntry[0]; return; }
            Entries = new StockEntry[n];
            for (int i = 0; i < n && !r.Overflow; i++)
                Entries[i] = new StockEntry { Slot = NetId.Read(r), Item = NetId.Read(r), Prefab = r.ReadString(128), Json = r.ReadJson(16 * 1024) };
        }
    }
}
