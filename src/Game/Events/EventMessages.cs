using ClimbTogether.Networking;

namespace ClimbTogether.Game.Events
{

    internal static class EvLimits
    {
        public const int IdBytes = 128;
        public const int NameBytes = 128;
        public const int MaxLocatorIds = 512;
        public const int MaxConsoleArgs = 16;
        public const int ConsoleArgBytes = 128;
        public const int ReplyBytes = 512;
        public static void Fail(BitReader r) => r.ReadBytes(1 << 27);
    }

    [NetMessage(MsgIds.EventsBase + 0, HostOnly = true)]
    internal struct EvStartedMsg : INetMessage
    {
        public string Id;
        public string Asset;
        public ushort Level;
        public byte TriggerPeer;

        public void Write(BitWriter w)
        {
            w.WriteString(Id, EvLimits.IdBytes); w.WriteString(Asset, EvLimits.NameBytes);
            w.WriteVarUInt(Level); w.WriteByte(TriggerPeer);
        }
        public void Read(BitReader r)
        {
            Id = r.ReadString(EvLimits.IdBytes); Asset = r.ReadString(EvLimits.NameBytes);
            Level = (ushort)r.ReadVarUInt(); TriggerPeer = r.ReadByte();
        }
    }

    [NetMessage(MsgIds.EventsBase + 1, HostOnly = true)]
    internal struct EvStoppedMsg : INetMessage
    {
        public string Id;
        public bool ViaStopEvent;
        public void Write(BitWriter w) { w.WriteString(Id, EvLimits.IdBytes); w.WriteBool(ViaStopEvent); }
        public void Read(BitReader r) { Id = r.ReadString(EvLimits.IdBytes); ViaStopEvent = r.ReadBool(); }
    }

    [NetMessage(MsgIds.EventsBase + 2, HostOnly = true)]
    internal struct EvStopAllMsg : INetMessage
    {
        public void Write(BitWriter w) { }
        public void Read(BitReader r) { }
    }

    [NetMessage(MsgIds.EventsBase + 3, HostOnly = true)]
    internal struct EvModulesTriggeredMsg : INetMessage
    {
        public string Id;
        public ushort ModuleIndex;
        public void Write(BitWriter w) { w.WriteString(Id, EvLimits.IdBytes); w.WriteVarUInt(ModuleIndex); }
        public void Read(BitReader r) { Id = r.ReadString(EvLimits.IdBytes); ModuleIndex = (ushort)r.ReadVarUInt(); }
    }

    [NetMessage(MsgIds.EventsBase + 4, RateLimit = 4)]
    internal struct EvStartRequestMsg : INetMessage
    {
        public string Id;
        public string Asset;
        public void Write(BitWriter w) { w.WriteString(Id, EvLimits.IdBytes); w.WriteString(Asset, EvLimits.NameBytes); }
        public void Read(BitReader r) { Id = r.ReadString(EvLimits.IdBytes); Asset = r.ReadString(EvLimits.NameBytes); }
    }

    [NetMessage(MsgIds.EventsBase + 5, HostOnly = true)]
    internal struct EvLocatorActiveMsg : INetMessage
    {
        public string Group;
        public bool State;
        public bool GroupFallback;
        public NetId[] Ids;

        public void Write(BitWriter w)
        {
            w.WriteString(Group, EvLimits.NameBytes); w.WriteBool(State); w.WriteBool(GroupFallback);
            int n = Ids == null ? 0 : System.Math.Min(Ids.Length, EvLimits.MaxLocatorIds);
            w.WriteVarUInt((uint)n);
            for (int i = 0; i < n; i++) Ids[i].Write(w);
        }
        public void Read(BitReader r)
        {
            Group = r.ReadString(EvLimits.NameBytes); State = r.ReadBool(); GroupFallback = r.ReadBool();
            uint n = r.ReadVarUInt();
            if (n > EvLimits.MaxLocatorIds) { n = 0; EvLimits.Fail(r); }
            Ids = new NetId[n];
            for (int i = 0; i < n; i++) Ids[i] = NetId.Read(r);
        }
    }

    [NetMessage(MsgIds.EventsBase + 6, HostOnly = true)]
    internal struct EvAnnouncementMsg : INetMessage
    {
        public string Clip;
        public string Tone;
        public bool Force;
        public void Write(BitWriter w) { w.WriteString(Clip, EvLimits.NameBytes); w.WriteString(Tone, EvLimits.NameBytes); w.WriteBool(Force); }
        public void Read(BitReader r) { Clip = r.ReadString(EvLimits.NameBytes); Tone = r.ReadString(EvLimits.NameBytes); Force = r.ReadBool(); }
    }

    [NetMessage(MsgIds.EventsBase + 7, HostOnly = true)]
    internal struct EvColdStateMsg : INetMessage
    {
        public bool HasBlizzard;
        public float Remaining;
        public void Write(BitWriter w) { w.WriteBool(HasBlizzard); w.WriteFloat(Remaining); }
        public void Read(BitReader r) { HasBlizzard = r.ReadBool(); Remaining = r.ReadFloat(); }
    }

    [NetMessage(MsgIds.EventsBase + 8, RateLimit = 1)]
    internal struct EvColdForceRequestMsg : INetMessage
    {
        public void Write(BitWriter w) { }
        public void Read(BitReader r) { }
    }

    [NetMessage(MsgIds.EventsBase + 9, HostOnly = true)]
    internal struct EvHerDomainMsg : INetMessage
    {
        public NetId Id;
        public float Remaining;
        public void Write(BitWriter w) { Id.Write(w); w.WriteFloat(Remaining); }
        public void Read(BitReader r) { Id = NetId.Read(r); Remaining = r.ReadFloat(); }
    }

    [NetMessage(MsgIds.EventsBase + 10, RateLimit = 4)]
    internal struct EvConsoleForwardMsg : INetMessage
    {
        public string Command;
        public string[] Args;

        public void Write(BitWriter w)
        {
            w.WriteString(Command, EvLimits.NameBytes);
            int n = Args == null ? 0 : System.Math.Min(Args.Length, EvLimits.MaxConsoleArgs);
            w.WriteVarUInt((uint)n);
            for (int i = 0; i < n; i++) w.WriteString(Args[i], EvLimits.ConsoleArgBytes);
        }
        public void Read(BitReader r)
        {
            Command = r.ReadString(EvLimits.NameBytes);
            uint n = r.ReadVarUInt();
            if (n > EvLimits.MaxConsoleArgs) { n = 0; EvLimits.Fail(r); }
            Args = new string[n];
            for (int i = 0; i < n; i++) Args[i] = r.ReadString(EvLimits.ConsoleArgBytes);
        }
    }

    [NetMessage(MsgIds.EventsBase + 11, HostOnly = true)]
    internal struct EvConsoleReplyMsg : INetMessage
    {
        public string Text;
        public bool Error;
        public void Write(BitWriter w) { w.WriteString(Text, EvLimits.ReplyBytes); w.WriteBool(Error); }
        public void Read(BitReader r) { Text = r.ReadString(EvLimits.ReplyBytes); Error = r.ReadBool(); }
    }

    [NetMessage(MsgIds.EventsBase + 12, HostOnly = true)]
    internal struct EvCheatPolicyMsg : INetMessage
    {
        public bool AllowClientCheats;
        public bool GamemodeAllowsCheats;
        public void Write(BitWriter w) { w.WriteBool(AllowClientCheats); w.WriteBool(GamemodeAllowsCheats); }
        public void Read(BitReader r) { AllowClientCheats = r.ReadBool(); GamemodeAllowsCheats = r.ReadBool(); }
    }

    [NetMessage(MsgIds.EventsBase + 13, HostOnly = true)]
    internal struct EvDoorMsg : INetMessage
    {
        public NetId Locator;
        public string Prefab;
        public uint Seq;
        public void Write(BitWriter w) { Locator.Write(w); w.WriteString(Prefab, EvLimits.NameBytes); w.WriteVarUInt(Seq); }
        public void Read(BitReader r) { Locator = NetId.Read(r); Prefab = r.ReadString(EvLimits.NameBytes); Seq = r.ReadVarUInt(); }
    }
}
