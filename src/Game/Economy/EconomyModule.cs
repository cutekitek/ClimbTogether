using System;
using System.Collections.Generic;
using ClimbTogether.Game.Interact;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Economy
{
    /// <summary>Client → host: change the shared run-roach pool by Delta (sequence-numbered for acks).</summary>
    [NetMessage(MsgIds.EconomyBase + 0, RateLimit = 60)]
    public struct RoachDelta : INetMessage
    {
        public ushort Seq; public int Delta;
        public void Write(BitWriter w) { w.WriteUShort(Seq); w.WriteVarInt(Delta); }
        public void Read(BitReader r) { Seq = r.ReadUShort(); Delta = r.ReadVarInt(); }
    }

    /// <summary>Host → all: authoritative run-roach balance + the last processed RoachDelta seq per peer.</summary>
    [NetMessage(MsgIds.EconomyBase + 1, HostOnly = true)]
    public struct RoachBalance : INetMessage
    {
        public int Run; public ushort Ack0, Ack1, Ack2, Ack3;
        public void Write(BitWriter w) { w.WriteVarInt(Run); w.WriteUShort(Ack0); w.WriteUShort(Ack1); w.WriteUShort(Ack2); w.WriteUShort(Ack3); }
        public void Read(BitReader r) { Run = r.ReadVarInt(); Ack0 = r.ReadUShort(); Ack1 = r.ReadUShort(); Ack2 = r.ReadUShort(); Ack3 = r.ReadUShort(); }
        public ushort AckFor(byte peer) => peer == 0 ? Ack0 : peer == 1 ? Ack1 : peer == 2 ? Ack2 : peer == 3 ? Ack3 : (ushort)0;
    }

    /// <summary>
    /// Run roaches (CL_GameManager.runRoaches) are ONE shared, host-authoritative pool. Host: vanilla AddRoaches, the
    /// balance is polled and broadcast on change (catches every mutation path incl. SetRoaches). Client: AddRoaches
    /// from its own gameplay (slot deposits, roach banker...) becomes a RoachDelta request and is shown optimistically
    /// (host balance + unacknowledged deltas); AddRoaches inside remote/mirrored interactions is dropped (the host
    /// runs those authoritatively). Global roaches (the per-save bank) are never touched.
    /// </summary>
    public sealed class EconomyModule : CtModule
    {
        public override string Name => "Economy";
        public override int Order => 40;

        // host
        private static readonly ushort[] _acks = new ushort[NetConst.MaxPlayers];
        private static int _lastSent = int.MinValue;
        private static bool _dirty;
        // client
        private static int _hostRun;
        private static bool _haveHost;
        private static ushort _seq;
        private static readonly List<(ushort seq, int delta)> _unacked = new List<(ushort, int)>();
        public static int Requests, Denied;

        public override void Init()
        {
            Net.On<RoachDelta>(OnDelta);
            Net.On<RoachBalance>(OnBalance);
            JoinSync.Register("economy", 20, w => { w.WriteVarInt(CL_GameManager.runRoaches); }, r =>
            {
                int run = r.ReadVarInt();
                if (r.Overflow) return;
                _hostRun = Mathf.Clamp(run, 0, 999); _haveHost = true; _unacked.Clear();
                Enforce();
            });
            Perks.Init();
        }

        public override void OnSessionStarted() { Reset(); _dirty = true; }
        public override void OnSessionEnded(string reason) { Reset(); Perks.Reset(); PerkComputers.Reset(); }
        public override void OnPeerJoined(NetPeerInfo peer) { if (Net.IsHost) { _acks[peer.Id % NetConst.MaxPlayers] = 0; _dirty = true; } }
        public override void OnPeerLeft(NetPeerInfo peer) { Perks.OnPeerLeft(peer.Id); }

        private static void Reset()
        {
            Array.Clear(_acks, 0, _acks.Length);
            _lastSent = int.MinValue; _dirty = false;
            _haveHost = false; _seq = 0; _unacked.Clear();
        }

        public override void Update()
        {
            if (!Net.Active) return;
            if (Net.IsHost)
            {
                int run = CL_GameManager.runRoaches;
                if (run != _lastSent || _dirty)
                {
                    _lastSent = run; _dirty = false;
                    Net.Send(new RoachBalance { Run = run, Ack0 = _acks[0], Ack1 = _acks[1], Ack2 = _acks[2], Ack3 = _acks[3] }, Target.Others);
                }
            }
            else Enforce();
            Perks.Update();
        }

        /// <summary>CL_GameManager.AddRoaches prefix. True = run vanilla.</summary>
        internal static bool BeforeAddRoaches(ref int i, bool global)
        {
            if (Net.IsHost) RoachIncome.HostScale(ref i, global);   // income x player count, applied once, on the host
            if (!Net.Active || global || Net.IsHost) return true;
            if (InteractScope.ClientWorldEffectsBlocked) return false;    // the host performs this change itself
            if (i == 0) return false;
            i = Mathf.Clamp(i, -999, 999);
            _seq++;
            _unacked.Add((_seq, i));
            Requests++;
            Net.Send(new RoachDelta { Seq = _seq, Delta = i }, Target.Host);
            Enforce();
            return false;
        }

        private static void OnDelta(RoachDelta m, MessageContext ctx)
        {
            if (!Net.IsHost || ctx.IsLocal || ctx.Sender >= NetConst.MaxPlayers) return;
            int d = Mathf.Clamp(m.Delta, -999, 999);
            int run = CL_GameManager.runRoaches;
            if (d < 0 && run + d < 0) Denied++;                           // cannot afford: refuse, the ack corrects the client
            else CL_GameManager.AddRoaches(d);
            _acks[ctx.Sender] = m.Seq;
            _dirty = true;
        }

        private static void OnBalance(RoachBalance m, MessageContext ctx)
        {
            if (!ctx.FromHost || Net.IsHost) return;
            _hostRun = Mathf.Clamp(m.Run, 0, 999); _haveHost = true;
            ushort ack = m.AckFor(Net.LocalPeer);
            _unacked.RemoveAll(u => (short)(u.seq - ack) <= 0);
            Enforce();
        }

        /// <summary>Client: displayed balance = host balance + pending own changes; overrides any local mutation.</summary>
        private static void Enforce()
        {
            if (!_haveHost) return;
            int v = _hostRun;
            foreach (var u in _unacked) v += RoachIncome.DisplayDelta(u.delta);
            v = Mathf.Clamp(v, 0, 999);
            if (CL_GameManager.runRoaches != v) CL_GameManager.runRoaches = v;
        }

        public static string Describe()
            => Net.IsHost ? $"roaches(host) run={CL_GameManager.runRoaches} acks={string.Join(",", _acks)} denied={Denied}"
                          : $"roaches(client) shown={CL_GameManager.runRoaches} host={_hostRun} unacked={_unacked.Count} req={Requests}";
    }

    [HarmonyPatch(typeof(CL_GameManager), nameof(CL_GameManager.AddRoaches))]
    [CriticalPatch]
    internal static class Patch_CL_GameManager_AddRoaches
    {
        private static bool Prefix(ref int i, bool global) => EconomyModule.BeforeAddRoaches(ref i, global);
    }

    public static class EconomyDebug
    {
        public static string Describe() => EconomyModule.Describe() + "; " + Perks.Describe() + "; " + PerkComputers.Describe();
    }
}
