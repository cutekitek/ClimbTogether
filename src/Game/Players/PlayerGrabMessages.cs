using System.Collections.Generic;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    internal static class GrabMsgIds
    {
        public const ushort Report = MsgIds.PlayersBase + 40;
        public const ushort Table = MsgIds.PlayersBase + 41;
        public const ushort Drop = MsgIds.PlayersBase + 42;
        public const ushort Impulse = MsgIds.PlayersBase + 43;
        public const ushort Reach = MsgIds.PlayersBase + 46;
    }

    internal static class GrabWire
    {
        public static void WriteHand(BitWriter w, GrabHand h)
        {
            w.WriteBits((uint)h.Kind, 2);
            if (h.Kind == GrabTarget.Player) w.WriteBits(h.Peer, 4);
        }

        public static GrabHand ReadHand(BitReader r)
        {
            var h = new GrabHand { Kind = (GrabTarget)r.ReadBits(2) };
            if (h.Kind == GrabTarget.Player) h.Peer = (byte)r.ReadBits(4);
            else if (h.Kind != GrabTarget.World) h.Kind = GrabTarget.None;
            return h;
        }

        public static void WriteLinks(BitWriter w, in GrabLinks l)
        {
            w.WriteBits(l.Peer, 4);
            WriteHand(w, l.H0); WriteHand(w, l.H1);
            w.WriteBool(l.Grounded);
        }

        public static GrabLinks ReadLinks(BitReader r)
        {
            var l = new GrabLinks { Peer = (byte)r.ReadBits(4) };
            l.H0 = ReadHand(r); l.H1 = ReadHand(r);
            l.Grounded = r.ReadBool();
            return l;
        }
    }

    [NetMessage(GrabMsgIds.Report, RateLimit = 30)]
    public struct GrabReportMsg : INetMessage
    {
        public GrabLinks Links;
        public void Write(BitWriter w) => GrabWire.WriteLinks(w, in Links);
        public void Read(BitReader r) => Links = GrabWire.ReadLinks(r);
    }

    [NetMessage(GrabMsgIds.Table, HostOnly = true, RateLimit = 60)]
    public struct GrabTableMsg : INetMessage
    {
        public bool Enabled;
        public List<GrabLinks> Entries;

        public void Write(BitWriter w)
        {
            w.WriteBool(Enabled);
            int n = Entries == null ? 0 : Mathf.Min(Entries.Count, 15);
            w.WriteBits((uint)n, 4);
            for (int i = 0; i < n; i++) GrabWire.WriteLinks(w, Entries[i]);
        }

        public void Read(BitReader r)
        {
            Enabled = r.ReadBool();
            int n = (int)r.ReadBits(4);
            Entries = new List<GrabLinks>(n);
            for (int i = 0; i < n && !r.Overflow; i++) Entries.Add(GrabWire.ReadLinks(r));
        }
    }

    [NetMessage(GrabMsgIds.Drop, HostOnly = true, RateLimit = 30)]
    public struct GrabDropMsg : INetMessage
    {
        public byte HandMask;
        public byte Reason;
        public void Write(BitWriter w) { w.WriteBits(HandMask, 2); w.WriteBits(Reason, 3); }
        public void Read(BitReader r) { HandMask = (byte)r.ReadBits(2); Reason = (byte)r.ReadBits(3); }
    }

    public enum GrabDropReason : byte { Loop = 1, TargetGone = 2, Disabled = 3, Self = 4, NotReaching = 5 }

    [NetMessage(GrabMsgIds.Reach, RateLimit = 40)]
    public struct GrabReachMsg : INetMessage
    {
        public byte Mask;
        public void Write(BitWriter w) => w.WriteBits(Mask, 2);
        public void Read(BitReader r) => Mask = (byte)r.ReadBits(2);
    }

    [NetMessage(GrabMsgIds.Impulse, RateLimit = 150)]
    public struct GrabImpulseMsg : INetMessage
    {
        public byte Grabber, Supporter;
        public Vector3 Impulse;
        public byte Steps;
        public void Write(BitWriter w) { w.WriteBits(Grabber, 4); w.WriteBits(Supporter, 4); w.WriteVector3(Impulse); w.WriteByte(Steps); }
        public void Read(BitReader r) { Grabber = (byte)r.ReadBits(4); Supporter = (byte)r.ReadBits(4); Impulse = r.ReadVector3(); Steps = r.ReadByte(); }
    }
}
