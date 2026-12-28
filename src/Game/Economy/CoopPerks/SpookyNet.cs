using System.Collections.Generic;
using ClimbTogether.Game.Players;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Economy.CoopPerks
{
    [NetMessage(MsgIds.EconomyBase + 20, RateLimit = 2)]
    public struct SpookyPullMsg : INetMessage
    {
        public byte Target, Hand;
        public void Write(BitWriter w) { w.WriteByte(Target); w.WriteByte(Hand); }
        public void Read(BitReader r) { Target = r.ReadByte(); Hand = r.ReadByte(); }
    }

    [NetMessage(MsgIds.EconomyBase + 21, HostOnly = true)]
    public struct SpookyPullApplyMsg : INetMessage
    {
        public byte Puller, Hand; public bool Hanging; public ushort Level; public Vector3 LocalPos;
        public void Write(BitWriter w) { w.WriteByte(Puller); w.WriteByte(Hand); w.WriteBool(Hanging); w.WriteVarUInt(Level); w.WritePos(LocalPos); }
        public void Read(BitReader r) { Puller = r.ReadByte(); Hand = r.ReadByte(); Hanging = r.ReadBool(); Level = (ushort)r.ReadVarUInt(); LocalPos = r.ReadPos(); }
    }

    [NetMessage(MsgIds.EconomyBase + 22, RateLimit = 4)]
    public struct SpookyPullDoneMsg : INetMessage
    {
        public byte Puller; public bool Ok, Busy;
        public void Write(BitWriter w) { w.WriteByte(Puller); w.WriteBool(Ok); w.WriteBool(Busy); }
        public void Read(BitReader r) { Puller = r.ReadByte(); Ok = r.ReadBool(); Busy = r.ReadBool(); }
    }

    [NetMessage(MsgIds.EconomyBase + 23, HostOnly = true)]
    public struct SpookyPullResultMsg : INetMessage
    {
        public byte Target; public bool Ok; public string Text;
        public void Write(BitWriter w) { w.WriteByte(Target); w.WriteBool(Ok); w.WriteString(Text ?? "", 200); }
        public void Read(BitReader r) { Target = r.ReadByte(); Ok = r.ReadBool(); Text = r.ReadString(200); }
    }

    internal static class SpookyNet
    {
        private static readonly Dictionary<byte, float> _hostLastUse = new Dictionary<byte, float>();
        private static readonly Dictionary<int, float> _hostPending = new Dictionary<int, float>();
        public static int HostAccepted, HostRefused, Applied;

        public static void Init()
        {
            Net.On<SpookyPullMsg>(OnPull);
            Net.On<SpookyPullApplyMsg>(OnApply);
            Net.On<SpookyPullDoneMsg>(OnDone);
            Net.On<SpookyPullResultMsg>(OnResult);
        }

        public static void Reset() { _hostLastUse.Clear(); _hostPending.Clear(); }

        public static void OnPeerLeft(byte peer)
        {
            _hostLastUse.Remove(peer);
            foreach (var k in new List<int>(_hostPending.Keys))
                if (k / 32 == peer || k % 32 == peer)
                {
                    _hostPending.Remove(k);
                    if (k / 32 != peer) { _hostLastUse.Remove((byte)(k / 32)); SendResult((byte)(k / 32), (byte)(k % 32), false, "Your teammate left."); }
                }
        }

        public static void RequestPull(byte target, byte hand)
        {
            var m = new SpookyPullMsg { Target = target, Hand = hand };
            if (Net.IsHost) HostHandle(Net.LocalPeer, m);
            else Net.Send(in m, Target.Host);
        }

        private static void OnPull(SpookyPullMsg m, MessageContext ctx)
        {
            if (!Net.IsHost || ctx.IsLocal || ctx.Sender >= NetConst.MaxPlayers) return;
            HostHandle(ctx.Sender, m);
        }

        private const string BusyText = "Your teammate is busy.";

        private static string HostCheck(byte puller, byte target, out NetPlayer a, out NetPlayer b)
        {
            a = PlayerRegistry.Get(puller);
            b = PlayerRegistry.Get(target);
            if (!CoopPerkConfig.Enabled) return "Co-op perks are off.";
            if (!CoopPerks.Owns(puller, CoopPerkIds.SpookyAction)) return "You don't have Spooky Action.";
            if (_hostLastUse.TryGetValue(puller, out float last) && Time.unscaledTime - last < SpookyAction.Cooldown - 1f) return "Spooky Action is still recharging.";
            if (puller == target || b == null || !b.InRun) return "No such teammate.";
            if (a == null || !a.Alive || !b.Alive || DeathFlow.IsHostDead(puller) || DeathFlow.IsHostDead(target)) return "Both of you must be alive.";
            if (!SpookyTargets.SameSpace(a.Level, b.Level)) return "You must be on the same level.";
            if (SpookyTargets.Riding(puller) || SpookyTargets.Riding(target)) return "Nobody can be pulled off a ride.";
            if (SpookyTargets.Busy(target)) return BusyText;
            if (Vector3.Distance(a.Position, b.Position) > SpookyAction.Range + SpookyAction.HostRangeTolerance) return "Your teammate is too far away.";
            return null;
        }

        private static void HostHandle(byte puller, SpookyPullMsg m)
        {
            string why = HostCheck(puller, m.Target, out var a, out _);
            if (why != null)
            {
                HostRefused++;
                CtLog.Info($"[CoopPerks] host: {PlayerGrab.NameOf(puller)} cannot pull {PlayerGrab.NameOf(m.Target)}: {why}");
                SendResult(puller, m.Target, false, why);
                return;
            }
            HostAccepted++;
            _hostLastUse[puller] = Time.unscaledTime;
            _hostPending[puller * 32 + m.Target] = Time.unscaledTime;
            bool hanging = puller == Net.LocalPeer
                ? (ENT_Player.GetPlayer()?.IsHanging() ?? false)
                : RemotePlayers.All.TryGetValue(puller, out var rp) && rp.HasState && rp.Current.Has(PoseFlags.Hanging);
            ushort level = LevelSpace.ToLocal(a.Position, out var local);
            var apply = new SpookyPullApplyMsg { Puller = puller, Hand = m.Hand, Hanging = hanging, Level = level, LocalPos = local };
            CtLog.Info($"[CoopPerks] host: {PlayerGrab.NameOf(puller)} pulls {PlayerGrab.NameOf(m.Target)} (hanging {hanging})");
            if (m.Target == Net.LocalPeer) Apply(apply);
            else Net.Send(in apply, Target.ToPeer(m.Target));
        }

        private static void SendResult(byte puller, byte target, bool ok, string text)
        {
            var r = new SpookyPullResultMsg { Target = target, Ok = ok, Text = text };
            if (puller == Net.LocalPeer) PerkModule_SpookyAction.Local?.OnPullResult(target, ok, text);
            else if (Net.GetPeer(puller) != null) Net.Send(in r, Target.ToPeer(puller));
        }

        private static void OnApply(SpookyPullApplyMsg m, MessageContext ctx)
        {
            if (!ctx.FromHost || ctx.IsLocal) return;
            Apply(m);
        }

        private static void Apply(SpookyPullApplyMsg m)
        {
            bool busy = SpookyTargets.Busy(ENT_Player.GetPlayer());
            string how = null;
            bool ok = !busy && TryArrive(m, out how);
            CtLog.Info($"[CoopPerks] pulled by {PlayerGrab.NameOf(m.Puller)}: {(ok ? how : busy ? "busy, staying here" : "no room, staying here")}");
            var done = new SpookyPullDoneMsg { Puller = m.Puller, Ok = ok, Busy = busy };
            if (Net.IsHost) HostDone(Net.LocalPeer, done);
            else Net.Send(in done, Target.Host);
        }

        private static bool TryArrive(SpookyPullApplyMsg m, out string how)
        {
            how = null;
            var me = ENT_Player.GetPlayer();
            if (me == null || Spectator.IsOutOfPlay(me)) return false;
            Vector3 at;
            if (RemotePlayers.All.TryGetValue(m.Puller, out var rp) && rp.Proxy != null && rp.Proxy.gameObject.activeInHierarchy) at = rp.Proxy.transform.position;
            else if (!LevelSpace.TryToWorld(m.Level, m.LocalPos, out at)) return false;
            int hand = SpookyTargets.FreeHand(me);
            if (m.Hanging && hand >= 0 && SpookyTargets.TryBelowBody(me, m.Puller, out var below, out var body))
            {
                SpookyAction.MoveLocal(me, below, at, true);
                SpookyAction.GrabBody(me, hand, body);
                how = "hanging from their hand";
            }
            else if (SpookyTargets.TryStand(me, at, out var stand))
            {
                SpookyAction.MoveLocal(me, stand, at, true);
                how = "standing next to them";
            }
            if (how == null) return false;
            Applied++;
            SpookyAction.PlayArrivalFx();
            SpookyAction.PlaySound(SpookyAction.Vanilla?.holdReleaseSound, me.transform.position);
            CtLog.Info($"[CoopPerks] Spooky Action: pulled by {PlayerGrab.NameOf(m.Puller)} ({how})");
            return true;
        }

        private static void OnDone(SpookyPullDoneMsg m, MessageContext ctx)
        {
            if (!Net.IsHost || ctx.IsLocal || ctx.Sender >= NetConst.MaxPlayers) return;
            HostDone(ctx.Sender, m);
        }

        private static void HostDone(byte target, SpookyPullDoneMsg m)
        {
            if (!_hostPending.Remove(m.Puller * 32 + target)) return;
            if (!m.Ok) _hostLastUse.Remove(m.Puller);
            SendResult(m.Puller, target, m.Ok, m.Ok ? null : m.Busy ? BusyText : "There is no room next to you.");
        }

        private static void OnResult(SpookyPullResultMsg m, MessageContext ctx)
        {
            if (!ctx.FromHost || ctx.IsLocal) return;
            PerkModule_SpookyAction.Local?.OnPullResult(m.Target, m.Ok, m.Text);
        }

        public static string Describe() => $"spooky host accepted={HostAccepted} refused={HostRefused} applied={Applied}";
    }
}
