using System;
using System.Collections.Generic;
using ClimbTogether.Game.Interact;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Economy
{
    [NetMessage(MsgIds.EconomyBase + 0, RateLimit = 60)]
    public struct RoachDelta : INetMessage
    {
        public ushort Seq; public int Delta; public bool FromBank;
        public void Write(BitWriter w) { w.WriteUShort(Seq); w.WriteVarInt(Delta); w.WriteBool(FromBank); }
        public void Read(BitReader r) { Seq = r.ReadUShort(); Delta = r.ReadVarInt(); FromBank = r.ReadBool(); }
    }

    [NetMessage(MsgIds.EconomyBase + 1, HostOnly = true)]
    public struct RoachBalance : INetMessage
    {
        public int Run; public ushort Ack; public bool Final;
        public void Write(BitWriter w)
        {
            w.WriteVarInt(Run); w.WriteUShort(Ack); w.WriteBool(Final);
        }
        public void Read(BitReader r)
        {
            Run = r.ReadVarInt(); Ack = r.ReadUShort(); Final = r.ReadBool();
        }
    }

    public sealed class EconomyModule : CtModule
    {
        public override string Name => "Economy";
        public override int Order => 40;

        private const int MaxStart = 20;
        private static readonly ushort[] _acks = new ushort[NetConst.MaxPlayers];
        private static int _lastSent = int.MinValue;
        private static bool _dirty;
        private static int _hostRun;
        private static bool _haveHost;
        private static ushort _seq;
        private static int _finalRun = -1;
        private static bool _banked;
        private static readonly List<(ushort seq, int shown)> _unacked = new List<(ushort, int)>();
        public static int Requests, Denied;

        public override void Init()
        {
            Net.On<RoachDelta>(OnDelta);
            Net.On<RoachBalance>(OnBalance);
            JoinSync.Register("economy", 20, w => { w.WriteVarInt(CL_GameManager.runRoaches); _dirty = true; }, r =>
            {
                int run = r.ReadVarInt();
                if (r.Overflow) return;
                _hostRun = Mathf.Clamp(run, 0, 999); _haveHost = true; _unacked.Clear();
                _finalRun = -1; _banked = false;
                Enforce();
            });
            Perks.Init();
        }

        public override void OnSessionStarted() { Reset(); _dirty = true; }
        public override void OnSessionEnded(string reason) { RoachIncome.LeftRun(); Reset(); Perks.Reset(); PerkComputers.Reset(); }
        public override void OnPeerJoined(NetPeerInfo peer) { if (Net.IsHost) { _acks[peer.Id % NetConst.MaxPlayers] = 0; _dirty = true; } }
        public override void OnPeerLeftRun(NetPeerInfo peer) { Perks.OnPeerLeft(peer.Id); }
        public override void OnSceneLoaded(string sceneName)
        {
            ResetRun();
            PerkComputers.Reset();
            if (!Net.Active) return;
            if (Net.IsHost) { _lastSent = int.MinValue; _dirty = true; }
            else { _haveHost = false; _unacked.Clear(); }
            Perks.Reset();
            SharedPerkEffects.Reset();
        }

        private static void Reset()
        {
            Array.Clear(_acks, 0, _acks.Length);
            _lastSent = int.MinValue; _dirty = false;
            _haveHost = false; _seq = 0; _unacked.Clear();
            ResetRun();
        }

        private static void ResetRun()
        {
            _finalRun = -1; _banked = false;
            RoachBank.Reset();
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
                    SendBalances(run, false);
                }
            }
            else Enforce();
            Perks.Update();
        }

        private static void SendBalances(int run, bool final)
        {
            foreach (var p in Net.Peers)
                if (!p.IsLocal && p.Id < NetConst.MaxPlayers)
                    Net.Send(new RoachBalance { Run = run, Ack = _acks[p.Id], Final = final }, Target.ToPeer(p.Id));
        }

        internal static bool BeforeAddRoaches(ref int i, bool global)
        {
            if (!global && RoachBank.AlreadyDeposited) return false;
            if (Net.IsHost) RoachIncome.HostScale(ref i, global);
            if (!Net.Active || global || Net.IsHost) return true;
            if (InteractScope.ClientWorldEffectsBlocked) return false;
            if (i == 0) return false;
            Submit(i, false);
            return false;
        }

        private static void Submit(int amount, bool fromBank)
        {
            amount = Mathf.Clamp(amount, -999, 999);
            _seq++;
            _unacked.Add((_seq, fromBank ? amount : RoachIncome.DisplayDelta(amount)));
            Requests++;
            Net.Send(new RoachDelta { Seq = _seq, Delta = amount, FromBank = fromBank }, Target.Host);
            Enforce();
        }

        internal static void Deposit(int amount)
        {
            if (Net.IsHost) CL_GameManager.AddRoaches(amount);
            else Submit(amount, false);
        }

        internal static void AddStart(int amount)
        {
            if (!Net.IsHost) Submit(amount, true);
        }

        private static void OnDelta(RoachDelta m, MessageContext ctx)
        {
            if (!Net.IsHost || ctx.IsLocal || ctx.Sender >= NetConst.MaxPlayers) return;
            int d = Mathf.Clamp(m.Delta, -999, 999);
            int run = CL_GameManager.runRoaches;
            if (m.FromBank)
            {
                if (d <= 0 || d > MaxStart || World.RunLifecycle.HostConfig?.Continued != false) Denied++;
                else
                {
                    CL_GameManager.runRoaches = Mathf.Min(run + d, 999);
                    CtLog.Info($"[Economy] #{ctx.Sender} starts with {d} roaches from their bank: shared roaches {run} -> {CL_GameManager.runRoaches}");
                }
            }
            else if (d < 0 && run + d < 0) Denied++;
            else CL_GameManager.AddRoaches(d);
            _acks[ctx.Sender] = m.Seq;
            _dirty = true;
        }

        private static void OnBalance(RoachBalance m, MessageContext ctx)
        {
            if (!ctx.FromHost || Net.IsHost) return;
            if (_banked || _finalRun >= 0) return;
            _hostRun = Mathf.Clamp(m.Run, 0, 999); _haveHost = true;
            if (m.Final) _finalRun = _hostRun;
            _unacked.RemoveAll(u => (short)(u.seq - m.Ack) <= 0);
            Enforce();
        }

        internal static void BeforeBank()
        {
            if (!Net.Active) return;
            if (Net.IsHost) { SendBalances(CL_GameManager.runRoaches, true); return; }
            Enforce();
            _banked = true;
        }

        private static void Enforce()
        {
            if (!_haveHost || _banked) return;
            int v = _finalRun >= 0 ? _finalRun : _hostRun;
            foreach (var u in _unacked) v += u.shown;
            v = Mathf.Clamp(v, 0, 999);
            if (CL_GameManager.runRoaches != v) CL_GameManager.runRoaches = v;
        }

        public static string Describe()
            => Net.IsHost ? $"roaches(host) run={CL_GameManager.runRoaches} acks={string.Join(",", _acks)} denied={Denied}"
                          : $"roaches(client) shown={CL_GameManager.runRoaches} host={_hostRun} unacked={_unacked.Count} req={Requests} final={_finalRun} banked={_banked}";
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
