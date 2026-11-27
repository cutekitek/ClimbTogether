using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    internal enum MassCmd : byte { SetSpeed, SetSpeedMult, SetActive, SetRubberband, SetVisual, SetIncrease, AdjustSpeed, Raise, SetHeight, MoveToHeight, ResetAffectors }

    /// <summary>
    /// World-script control of the death mass in a session (UT_GooController UnityEvents, goo speed zones, takeovers).
    /// <para>Vanilla scripts fire from the LOCAL player's position (entering a breakroom, a secret area, a region...).
    /// In a session every machine fires its own, and before this gate any of them changed the shared mass: a dead player
    /// parked in a breakroom, or a teammate entering a secret area, stopped / disabled the mass for everybody.</para>
    /// <para>Now every call becomes a command from the issuing peer (clients forward, they never change their local copy).
    /// The host ignores commands from dead / spectating issuers, records the stateful ones (active, speed multiplier,
    /// rubber band) per peer, and applies a command only when it comes from the chased (lowest living) player. When the
    /// chased player changes, that player's recorded state is applied (defaults for anything they never set).
    /// SetGooObjectActive / DestroyMass map to SetActive: the mass object is never disabled or destroyed in a session
    /// (that killed replication and every client's kill check). Goo visual overrides stay local presentation.</para>
    /// </summary>
    public static class MassGate
    {
        private sealed class Ctx { public bool? Active; public float? SpeedMult; public bool? Rubber; }

        private static readonly Dictionary<byte, Ctx> _ctx = new Dictionary<byte, Ctx>();
        private static readonly MethodInfo MoveSeq = AccessTools.Method(typeof(DEN_DeathFloor), "MoveToHeightSequence");
        internal static readonly AccessTools.FieldRef<DEN_DeathFloor, bool> Recentering = AccessTools.FieldRefAccess<DEN_DeathFloor, bool>("isRecentering");

        private static bool _haveBase;
        private static bool _baseActive = true, _baseRubber = true;
        private static float _baseSpeedMult = 1f;

        public static int Applied, Recorded, Ignored;
        [ThreadStatic] internal static bool InZone;

        internal static void Clear() { _ctx.Clear(); _haveBase = false; Applied = Recorded = Ignored = 0; }
        internal static void ForgetPeer(byte peer) => _ctx.Remove(peer);

        /// <summary>Host: the floor's own values when we first saw it are the defaults for a peer without context.</summary>
        internal static void CaptureBaseline(DEN_DeathFloor f)
        {
            if (_haveBase || f == null) return;
            _baseActive = MassNet.Active(f); _baseSpeedMult = MassNet.SpeedMult(f); _baseRubber = MassNet.Rubberband(f);
            _haveBase = true;
        }

        /// <summary>Patch helper for a local world-script call. True = run vanilla (single player / applying a command).</summary>
        internal static bool Local(MassCmd cmd, float v)
        {
            if (!Net.Active || Net.Suppressed) return true;
            if (Net.IsClient)
            {
                Net.Send(new MassCommandMsg { Cmd = (byte)cmd, Value = v }, Target.Host, Delivery.Reliable);
                return false; // the host's replicated state is authoritative; never change the local copy
            }
            Issue(Net.LocalPeer, cmd, v);
            return false;
        }

        internal static void OnCommand(MassCommandMsg m, MessageContext ctx)
        {
            if (!Net.IsHost || ctx.IsLocal) return;
            Issue(ctx.Sender, (MassCmd)m.Cmd, m.Value);
        }

        /// <summary>Host: a world script on <paramref name="peer"/>'s machine called a mass setter.</summary>
        internal static void Issue(byte peer, MassCmd cmd, float v)
        {
            var f = DEN_DeathFloor.instance;
            if (f == null || float.IsNaN(v) || float.IsInfinity(v) || cmd > MassCmd.ResetAffectors) return;
            var issuer = PlayerRegistry.Get(peer);
            if (issuer != null && !issuer.Alive)
            {
                Ignored++;
                CtLog.Debug($"[Entities] mass {cmd}({v:0.##}) from #{peer} ignored: issuer is not alive");
                return;
            }
            var chased = MassControl.ChaseTarget();
            bool forChased = chased == null || chased.Peer == peer;

            if (!_ctx.TryGetValue(peer, out var c)) _ctx[peer] = c = new Ctx();
            bool stateful = true;
            switch (cmd)
            {
                case MassCmd.SetActive: c.Active = v > 0.5f; break;
                case MassCmd.SetSpeedMult: c.SpeedMult = Mathf.Clamp(v, 0f, 100f); break;
                case MassCmd.SetRubberband: c.Rubber = v > 0.5f; break;
                case MassCmd.SetVisual: return; // local presentation only
                default: stateful = false; break;
            }
            if (!forChased)
            {
                if (stateful) Recorded++; else Ignored++;
                CtLog.Info($"[Entities] mass {cmd}({v:0.##}) from #{peer} {(stateful ? "recorded" : "ignored")}: mass chases {chased}");
                return;
            }
            Apply(f, cmd, v);
            CtLog.Info($"[Entities] mass {cmd}({v:0.##}) from #{peer} applied (chased {(chased != null ? chased.ToString() : "-")})");
        }

        private static void Apply(DEN_DeathFloor f, MassCmd cmd, float v)
        {
            using (Net.Suppress())
            {
                switch (cmd)
                {
                    case MassCmd.SetSpeed: f.SetSpeed(Mathf.Clamp(v, 0f, 1000f)); break;
                    case MassCmd.SetSpeedMult: f.SetSpeedMultiplier(Mathf.Clamp(v, 0f, 100f)); break;
                    case MassCmd.SetActive: f.SetActive(v > 0.5f); break;
                    case MassCmd.SetRubberband: f.SetRubberbandActive(v > 0.5f); break;
                    case MassCmd.SetIncrease: f.SetSpeedIncreaseMultiplier(Mathf.Clamp(v, 0f, 100f)); break;
                    case MassCmd.AdjustSpeed: f.AdjustSpeed(Mathf.Clamp(v, -100f, 100f)); break;
                    case MassCmd.Raise: f.RaiseOverTime(Mathf.Clamp(v, -1000f, 1000f)); break;
                    case MassCmd.SetHeight: f.SetHeight(v + LevelSpace.WorldOffset().y); break;
                    case MassCmd.MoveToHeight:
                        if (MoveSeq?.Invoke(f, new object[] { v + LevelSpace.WorldOffset().y }) is IEnumerator it) f.StartCoroutine(it);
                        break;
                    case MassCmd.ResetAffectors: f.StopAllCoroutines(); break;
                    default: return;
                }
            }
            Applied++;
        }

        /// <summary>Host: the mass now chases <paramref name="chased"/>: apply the world-script state recorded for them.</summary>
        internal static void OnChasedChanged(NetPlayer chased)
        {
            var f = DEN_DeathFloor.instance;
            if (f == null || chased == null) return;
            _ctx.TryGetValue(chased.Peer, out var c);
            bool active = c?.Active ?? _baseActive;
            float smult = c?.SpeedMult ?? _baseSpeedMult;
            bool rubber = c?.Rubber ?? _baseRubber;
            var changes = new List<string>();
            using (Net.Suppress())
            {
                if (MassNet.Active(f) != active && !Recentering(f)) { f.SetActive(active); changes.Add("active=" + active); }
                if (!Mathf.Approximately(MassNet.SpeedMult(f), smult)) { f.SetSpeedMultiplier(smult); changes.Add("speedMult=" + smult.ToString("0.##")); }
                if (MassNet.Rubberband(f) != rubber) { f.SetRubberbandActive(rubber); changes.Add("rubberband=" + rubber); }
            }
            if (changes.Count > 0) CtLog.Info($"[Entities] mass state for {chased}: {string.Join(", ", changes)}{(c == null ? " (defaults)" : "")}");
        }

        public static string Describe() => $"gate applied {Applied} recorded {Recorded} ignored {Ignored} contexts {_ctx.Count}";
    }

    /// <summary>World-script entry points into the mass (all mass-specific; vanilla when !Net.Active).</summary>
    [HarmonyPatch]
    internal static class MassGatePatches
    {
        private static float OffsetFree(float worldY) => worldY - LevelSpace.WorldOffset().y;

        [HarmonyPatch(typeof(DEN_DeathFloor), nameof(DEN_DeathFloor.SetSpeed), new[] { typeof(float) })]
        [HarmonyPrefix] private static bool SetSpeedP(float __0) => MassGate.Local(MassCmd.SetSpeed, __0);
        [HarmonyPatch(typeof(DEN_DeathFloor), nameof(DEN_DeathFloor.SetSpeedMultiplier))]
        [HarmonyPrefix] private static bool SetSpeedMultP(float __0) => MassGate.Local(MassCmd.SetSpeedMult, __0);
        [HarmonyPatch(typeof(DEN_DeathFloor), nameof(DEN_DeathFloor.SetActive))]
        [HarmonyPrefix] private static bool SetActiveP(bool __0) => MassGate.Local(MassCmd.SetActive, __0 ? 1f : 0f);
        [HarmonyPatch(typeof(DEN_DeathFloor), nameof(DEN_DeathFloor.SetRubberbandActive))]
        [HarmonyPrefix] private static bool SetRubberP(bool __0) => MassGate.Local(MassCmd.SetRubberband, __0 ? 1f : 0f);
        [HarmonyPatch(typeof(DEN_DeathFloor), nameof(DEN_DeathFloor.SetSpeedIncreaseMultiplier))]
        [HarmonyPrefix] private static bool SetIncP(float __0) => MassGate.Local(MassCmd.SetIncrease, __0);
        [HarmonyPatch(typeof(DEN_DeathFloor), nameof(DEN_DeathFloor.AdjustSpeed))]
        [HarmonyPrefix] private static bool AdjustP(float __0) => MassGate.Local(MassCmd.AdjustSpeed, __0);
        [HarmonyPatch(typeof(DEN_DeathFloor), nameof(DEN_DeathFloor.RaiseOverTime))]
        [HarmonyPrefix] private static bool RaiseP(float __0) => MassGate.Local(MassCmd.Raise, __0);
        [HarmonyPatch(typeof(DEN_DeathFloor), nameof(DEN_DeathFloor.SetHeight), new[] { typeof(float) })]
        [HarmonyPrefix] private static bool SetHeightP(float __0) => MassGate.Local(MassCmd.SetHeight, OffsetFree(__0));

        [HarmonyPatch(typeof(DEN_DeathFloor), nameof(DEN_DeathFloor.MoveToHeightOfTransform))]
        [HarmonyPrefix]
        private static bool MoveToP(Transform __0) => __0 == null || MassGate.Local(MassCmd.MoveToHeight, OffsetFree(__0.position.y));

        [HarmonyPatch(typeof(DEN_DeathFloor), nameof(DEN_DeathFloor.SetHeightRelativeToTransform))]
        [HarmonyPrefix]
        private static bool SetRelP(float __0, Transform __1) => __1 == null || MassGate.Local(MassCmd.SetHeight, OffsetFree(__1.position.y + __0));

        // ---- UT_GooController calls that bypass the DEN_DeathFloor setters ----

        [HarmonyPatch(typeof(UT_GooController), nameof(UT_GooController.SetGooObjectActive))]
        [HarmonyPrefix]
        private static bool GooObjectP(bool __0) => MassGate.Local(MassCmd.SetActive, __0 ? 1f : 0f);

        [HarmonyPatch(typeof(UT_GooController), nameof(UT_GooController.DestroyMass))]
        [HarmonyPrefix]
        private static bool DestroyP() => MassGate.Local(MassCmd.SetActive, 0f);

        [HarmonyPatch(typeof(UT_GooController), nameof(UT_GooController.ResetAffectors))]
        [HarmonyPrefix]
        private static bool ResetP() => MassGate.Local(MassCmd.ResetAffectors, 0f);

        // ---- goo speed zones: location-based, so they only count for the chased player ----

        [HarmonyPatch(typeof(UT_GooSpeedZone), "Update")]
        [HarmonyPrefix]
        private static void ZonePrefix() { MassGate.InZone = Net.Active; }

        [HarmonyPatch(typeof(UT_GooSpeedZone), "Update")]
        [HarmonyFinalizer]
        private static void ZoneFinalizer() { MassGate.InZone = false; }

        [HarmonyPatch(typeof(DEN_DeathFloor), nameof(DEN_DeathFloor.SetUpdateSpeedMultiplier))]
        [HarmonyPrefix]
        private static bool FrameMultPrefix(DEN_DeathFloor __instance, float __0)
        {
            if (!Net.Active) return true;
            if (MassGate.InZone)
            {
                if (Net.IsClient) { if (__instance.gameObject.activeInHierarchy) MassControl.CaptureClientZoneMult(__0); return true; }
                var chased = MassControl.ChaseTarget();
                return chased == null || chased.IsLocal; // host's own zone: only while the host is the chased player
            }
            if (Net.IsClient && __instance.gameObject.activeInHierarchy) MassControl.CaptureClientFrameMult(__0);
            return true;
        }

        // ---- takeovers (mass pinned to a scripted transform) ----

        [HarmonyPatch(typeof(UT_GooTakeover), "Update")]
        [HarmonyPrefix]
        private static bool TakeoverPrefix(UT_GooTakeover __instance)
        {
            if (!Net.Active || __instance == null || !__instance.active) return true;
            if (Net.IsClient) return false; // height is replicated
            var chased = MassControl.ChaseTarget();
            if (chased == null || chased.IsLocal) return true;
            ushort lvl = LevelSpace.LevelOf(__instance.transform);
            return lvl != LevelSpace.NoLevel && lvl == chased.Level;
        }
    }
}
