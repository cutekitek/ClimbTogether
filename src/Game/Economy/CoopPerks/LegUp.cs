using System;
using System.Collections.Generic;
using ClimbTogether.Game.Players;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Economy.CoopPerks
{
    public static class LegUp
    {
        public const float JumpMult = 1.5f;
        public const float JumpStrainMult = 0.6f;
        public const float StrainRate = 0.5f;
        public const float CarryGrip = 0.25f;
        public const float JumpQuietSeconds = 0.25f;

        private struct Defaults { public float Jump, Strain, Rate; }

        private static readonly Dictionary<CL_Handhold, Defaults> _tuned = new Dictionary<CL_Handhold, Defaults>();
        private static readonly List<CL_Handhold> _scratch = new List<CL_Handhold>();
        public static int Quieted;

        public static bool IgnoreLoad => CoopPerkConfig.Enabled && CoopPerks.LocalHas(CoopPerkIds.LegUp);

        public static bool PeerOwns(byte peer) => peer != NetConst.InvalidPeer && CoopPerkConfig.Enabled && Perks.RemoteHas(peer, CoopPerkIds.LegUp);

        internal static void Tick()
        {
            bool on = CoopPerkConfig.Enabled;
            foreach (var kv in PlayerGrab.Bodies)
            {
                var hold = kv.Value != null ? kv.Value.Hold : null;
                if (hold == null) continue;
                bool want = on && Perks.RemoteHas(kv.Key, CoopPerkIds.LegUp);
                bool tuned = _tuned.ContainsKey(hold);
                if (want && !tuned)
                {
                    _tuned[hold] = new Defaults { Jump = hold.jumpMult, Strain = hold.jumpStrainMult, Rate = hold.strainRate };
                    hold.jumpMult = JumpMult;
                    hold.jumpStrainMult = JumpStrainMult;
                    hold.strainRate *= StrainRate;
                    CtLog.Info($"[CoopPerks] Leg Up: {PlayerGrab.NameOf(kv.Key)}'s hand is a leg up (jump x{JumpMult}, jump grip x{JumpStrainMult}, hang drain x{StrainRate})");
                }
                else if (!want && tuned) Restore(hold);
            }
            _scratch.Clear();
            foreach (var h in _tuned.Keys) if (h == null) _scratch.Add(h);
            foreach (var h in _scratch) _tuned.Remove(h);
        }

        private static void Restore(CL_Handhold hold)
        {
            if (!_tuned.TryGetValue(hold, out var d)) return;
            _tuned.Remove(hold);
            if (hold == null) return;
            hold.jumpMult = d.Jump;
            hold.jumpStrainMult = d.Strain;
            hold.strainRate = d.Rate;
        }

        internal static void Reset()
        {
            if (_tuned.Count == 0) return;
            foreach (var h in new List<CL_Handhold>(_tuned.Keys)) Restore(h);
            _tuned.Clear();
        }

        internal static bool AnyoneHangingFromMe()
        {
            byte me = Net.LocalPeer;
            foreach (var l in PlayerGrab.Table)
                if (l.Peer != me && l.HandsOn(me) > 0) return true;
            return false;
        }

        internal static void BeforeLocalJump(ENT_Player p)
        {
            if (!CoopPerkConfig.Enabled || p == null || p.hands == null || p != ENT_Player.playerObject) return;
            for (int i = 0; i < p.hands.Length; i++)
            {
                byte s = PlayerGrab.HeldPeer(p.hands[i]);
                if (!PeerOwns(s)) continue;
                PlayerGrab.Quiet(s, JumpQuietSeconds);
                Quieted++;
            }
        }

        public static string Describe() => $"legup tuned holds {_tuned.Count} quiet jumps {Quieted} ignoreLoad {IgnoreLoad}";
    }

    [Serializable]
    public class PerkModule_LegUp : CoopPerkModule
    {
        private CoopBuff _buff;
        private float _applied;

        public override void Initialize(Perk p, bool firstTime)
        {
            base.Initialize(p, firstTime);
            _buff = new CoopBuff("ct_legup", ("addGripStrength", LegUp.CarryGrip));
        }

        public override void Update()
        {
            base.Update();
            if (Owner == null || Player == null || _buff == null) return;
            bool carrying = CoopPerkConfig.Enabled && !Spectator.IsOutOfPlay(Player) && LegUp.AnyoneHangingFromMe();
            _applied = Mathf.MoveTowards(_applied, carrying ? 1f : 0f, Time.deltaTime * 4f);
            _buff.Set(Player, _applied);
        }

        public override void OnDestroy(Perk p)
        {
            _buff?.Clear();
            base.OnDestroy(p);
        }

        public override string GetCounterString() => _applied > 0.5f ? "CARRYING" : "";
    }

    [HarmonyPatch(typeof(ENT_Player), nameof(ENT_Player.Jump))]
    internal static class Patch_ENT_Player_Jump_LegUp
    {
        private static void Prefix(ENT_Player __instance)
        {
            if (!Net.Active) return;
            try { LegUp.BeforeLocalJump(__instance); }
            catch (Exception e) { CtLog.Debug("[CoopPerks] leg up jump: " + e.Message); }
        }
    }
}
