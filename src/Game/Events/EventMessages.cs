using ClimbTogether.Networking;

namespace ClimbTogether.Game.Events
{
    // Wire messages of the Events workstream. Ids: MsgIds.EventsBase + 0..31 (416..447).
    // Host-only messages are dropped at ingress when a client sends them; client→host requests are rate limited and
    // validated again in their handlers (never trust ids, lengths or peers from the payload).

    internal static class EvLimits
    {
        public const int IdBytes = 128;
        public const int NameBytes = 128;
        public const int MaxLocatorIds = 512;
        public const int MaxConsoleArgs = 16;
        public const int ConsoleArgBytes = 128;
        public const int ReplyBytes = 512;
        /// <summary>Marks the reader as overflowed (the registry then drops the message).</summary>
        public static void Fail(BitReader r) => r.ReadBytes(1 << 27);
    }

    /// <summary>Host → all: a session event started on the host (clients start the same asset without rolling).</summary>
    [NetMessage(MsgIds.EventsBase + 0, HostOnly = true)]
    internal struct EvStartedMsg : INetMessage
    {
        public string Id;          // SessionEvent.id
        public string Asset;       // asset name without "(Clone)" (fallback lookup)
        public ushort Level;       // LevelSpace id of the start level (NoLevel if unknown)
        public byte TriggerPeer;   // whose level/context triggered the roll (host = 0)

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

    /// <summary>Host → all: an event ended. <see cref="ViaStopEvent"/>: ended through SessionEvent.StopEvent (run OnModuleDestroy) vs bare RemoveEvent.</summary>
    [NetMessage(MsgIds.EventsBase + 1, HostOnly = true)]
    internal struct EvStoppedMsg : INetMessage
    {
        public string Id;
        public bool ViaStopEvent;
        public void Write(BitWriter w) { w.WriteString(Id, EvLimits.IdBytes); w.WriteBool(ViaStopEvent); }
        public void Read(BitReader r) { Id = r.ReadString(EvLimits.IdBytes); ViaStopEvent = r.ReadBool(); }
    }

    /// <summary>Host → all: CL_EventManager.StopAllEvents ran on the host.</summary>
    [NetMessage(MsgIds.EventsBase + 2, HostOnly = true)]
    internal struct EvStopAllMsg : INetMessage
    {
        public void Write(BitWriter w) { }
        public void Read(BitReader r) { }
    }

    /// <summary>Host → all: a trigger module (AddModuleAfterTrigger / CameraDirectionCheck) fired on the host.</summary>
    [NetMessage(MsgIds.EventsBase + 3, HostOnly = true)]
    internal struct EvModulesTriggeredMsg : INetMessage
    {
        public string Id;
        public ushort ModuleIndex; // index in the live clone's SessionEvent.modules
        public void Write(BitWriter w) { w.WriteString(Id, EvLimits.IdBytes); w.WriteVarUInt(ModuleIndex); }
        public void Read(BitReader r) { Id = r.ReadString(EvLimits.IdBytes); ModuleIndex = (ushort)r.ReadVarUInt(); }
    }

    /// <summary>Client → host: a level script on the client called CL_EventManager.StartEvent (host decides).</summary>
    [NetMessage(MsgIds.EventsBase + 4, RateLimit = 4)]
    internal struct EvStartRequestMsg : INetMessage
    {
        public string Id;
        public string Asset;
        public void Write(BitWriter w) { w.WriteString(Id, EvLimits.IdBytes); w.WriteString(Asset, EvLimits.NameBytes); }
        public void Read(BitReader r) { Id = r.ReadString(EvLimits.IdBytes); Asset = r.ReadString(EvLimits.NameBytes); }
    }

    /// <summary>Host → all: SessionEventModule_LocatorSetActive changed locators. Keyed by StaticIds; group fallback for unindexed ones.</summary>
    [NetMessage(MsgIds.EventsBase + 5, HostOnly = true)]
    internal struct EvLocatorActiveMsg : INetMessage
    {
        public string Group;
        public bool State;
        public bool GroupFallback; // some host locators had no static id: client also applies to its unindexed group members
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
            if (n > EvLimits.MaxLocatorIds) { n = 0; EvLimits.Fail(r); } // marks Overflow: message dropped
            Ids = new NetId[n];
            for (int i = 0; i < n; i++) Ids[i] = NetId.Read(r);
        }
    }

    /// <summary>Host → all: an announcement played from host-only event logic (Cheatrooms_Jack) – clients play it once.</summary>
    [NetMessage(MsgIds.EventsBase + 6, HostOnly = true)]
    internal struct EvAnnouncementMsg : INetMessage
    {
        public string Clip;
        public string Tone;
        public bool Force;
        public void Write(BitWriter w) { w.WriteString(Clip, EvLimits.NameBytes); w.WriteString(Tone, EvLimits.NameBytes); w.WriteBool(Force); }
        public void Read(BitReader r) { Clip = r.ReadString(EvLimits.NameBytes); Tone = r.ReadString(EvLimits.NameBytes); Force = r.ReadBool(); }
    }

    /// <summary>Host → all: Event_Cold blizzard started (host schedules; clients never roll).</summary>
    [NetMessage(MsgIds.EventsBase + 7, HostOnly = true)]
    internal struct EvColdStateMsg : INetMessage
    {
        public bool HasBlizzard;
        public float Remaining;
        public void Write(BitWriter w) { w.WriteBool(HasBlizzard); w.WriteFloat(Remaining); }
        public void Read(BitReader r) { HasBlizzard = r.ReadBool(); Remaining = r.ReadFloat(); }
    }

    /// <summary>Client → host: a client-side Event_Cold_Controller asked for a forced blizzard.</summary>
    [NetMessage(MsgIds.EventsBase + 8, RateLimit = 1)]
    internal struct EvColdForceRequestMsg : INetMessage
    {
        public void Write(BitWriter w) { }
        public void Read(BitReader r) { }
    }

    /// <summary>Host → all: Event_HerDomain countdown started (static object id + remaining seconds at send time).</summary>
    [NetMessage(MsgIds.EventsBase + 9, HostOnly = true)]
    internal struct EvHerDomainMsg : INetMessage
    {
        public NetId Id;
        public float Remaining;
        public void Write(BitWriter w) { Id.Write(w); w.WriteFloat(Remaining); }
        public void Read(BitReader r) { Id = NetId.Read(r); Remaining = r.ReadFloat(); }
    }

    /// <summary>Client → host: a world-affecting console command typed on a client. The host decides.</summary>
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

    /// <summary>Host → one client: result of a forwarded console command (display text only, never executed).</summary>
    [NetMessage(MsgIds.EventsBase + 11, HostOnly = true)]
    internal struct EvConsoleReplyMsg : INetMessage
    {
        public string Text;
        public bool Error;
        public void Write(BitWriter w) { w.WriteString(Text, EvLimits.ReplyBytes); w.WriteBool(Error); }
        public void Read(BitReader r) { Text = r.ReadString(EvLimits.ReplyBytes); Error = r.ReadBool(); }
    }

    /// <summary>Host → clients: whether forwarded cheat commands are accepted.</summary>
    [NetMessage(MsgIds.EventsBase + 12, HostOnly = true)]
    internal struct EvCheatPolicyMsg : INetMessage
    {
        public bool AllowClientCheats;
        public bool GamemodeAllowsCheats;
        public void Write(BitWriter w) { w.WriteBool(AllowClientCheats); w.WriteBool(GamemodeAllowsCheats); }
        public void Read(BitReader r) { AllowClientCheats = r.ReadBool(); GamemodeAllowsCheats = r.ReadBool(); }
    }
}
