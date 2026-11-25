using System;
using System.Collections.Generic;
using System.Reflection;
using ClimbTogether.Game.Players;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    /// <summary>
    /// Knock-off and grip damage on remote victims. Vanilla only applies <c>DropHang</c> / <c>DamageGripStrength</c>
    /// when the hit object carries an <c>ENT_Player</c>; a remote player's <see cref="RemotePlayerProxy"/> does not,
    /// so these effects were lost (or threw). Each hit site detects a proxy victim and sends a
    /// <see cref="GripHitMsg"/> to the owning peer, which replays the exact vanilla call on its real ENT_Player.
    /// Sites: DenizenAttackModule_Basic.AttackClass melee (OnAttackHit), DenizenAttackModule_Basic.OnCollisionEnter
    /// (charge), DEN_BasicFlier.OnCollisionEnter, DEN_Drone.OnCollisionEnter (charge), Barnacle_Tongue_Basic
    /// .ScanForHitEntity and Projectile.HitInteractions (see <see cref="ProjectilePatches"/>).
    /// </summary>
    public static class GripForward
    {
        public static int Sent, Applied;

        internal static RemotePlayerProxy Proxy(GameEntity e) => e as RemotePlayerProxy;

        internal static void Send(RemotePlayerProxy proxy, GripHitMsg m)
        {
            if (!Net.Active || proxy == null || proxy.dead || proxy.OwnerPeer == Net.LocalPeer) return;
            if ((m.Flags & GripHitMsg.FlagDrop) == 0 && !(m.Stamina > 0f)) return;
            Net.Send(m, Target.ToPeer(proxy.OwnerPeer), Delivery.Reliable);
            Sent++;
        }

        /// <summary>Owner side: replay on the local ENT_Player.</summary>
        internal static void OnMessage(GripHitMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal || !Net.Active) return;
            var p = ENT_Player.GetPlayer();
            if (p == null || p.dead || Spectator.Active) return;
            float cooldown = Mathf.Clamp(float.IsNaN(m.Cooldown) ? 0.1f : m.Cooldown, 0f, 2f);
            float threshold = float.IsNaN(m.Threshold) ? -1f : Mathf.Clamp(m.Threshold, -1f, 100f);
            float stamina = float.IsNaN(m.Stamina) ? 0f : Mathf.Clamp(m.Stamina, 0f, 100f);
            bool canResist = (m.Flags & GripHitMsg.FlagCanResist) != 0;
            try
            {
                using (Net.Suppress())
                {
                    if ((m.Flags & GripHitMsg.FlagDrop) != 0)
                    {
                        bool pass = (m.Flags & GripHitMsg.FlagGate) == 0 || threshold < 0f || p.GetAverageGripStrength(true) < threshold;
                        if (pass)
                        {
                            if ((m.Flags & GripHitMsg.FlagWithThreshold) != 0)
                                p.DropHangWithThreshold(threshold, 1f, false, "drop", canResist);
                            else
                                p.DropHang(cooldown, 1f, false, "drop", canResist);
                        }
                    }
                    if (stamina > 0f) p.DamageGripStrength(stamina, (m.Flags & GripHitMsg.FlagOnlyHanging) != 0);
                }
                Applied++;
            }
            catch (Exception e) { CtLog.Debug("[Entities] grip hit: " + e.Message); }
        }

        /// <summary>Message for a DenizenAttackModule_Basic attack (melee rule: gated DropHang).</summary>
        internal static GripHitMsg FromAttack(DenizenAttackModule_Basic.AttackClass a, bool withThreshold)
        {
            byte f = GripHitMsg.FlagGate | GripHitMsg.FlagCanResist;
            if (a.meleeAttackDropHang) f |= GripHitMsg.FlagDrop;
            if (withThreshold) f |= GripHitMsg.FlagWithThreshold;
            if (a.meleeStaminaDamageOnlyToActiveHands) f |= GripHitMsg.FlagOnlyHanging;
            return new GripHitMsg { Flags = f, Cooldown = 0.1f, Threshold = a.dropHangMinimumStaminaThreshhold, Stamina = a.meleeStaminaDamage };
        }

        internal static GripHitMsg Drop(float cooldown) =>
            new GripHitMsg { Flags = GripHitMsg.FlagDrop | GripHitMsg.FlagCanResist, Cooldown = cooldown, Threshold = -1f };
    }

    [HarmonyPatch]
    internal static class GripForwardPatches
    {
        // ---------------- melee (both MeleeHitCheck branches end in OnAttackHit for the victim) ----------------

        [HarmonyPatch(typeof(DenizenAttackModule_Basic.AttackClass), "OnAttackHit")]
        [HarmonyPostfix]
        private static void MeleePostfix(DenizenAttackModule_Basic.AttackClass __instance, GameEntity __0)
        {
            if (!Net.Active || __instance == null) return;
            var proxy = GripForward.Proxy(__0);
            if (proxy == null || __instance.attackType != DenizenAttackModule_Basic.AttackClass.AttackType.melee) return;
            if (!__instance.meleeAttackDropHang && !(__instance.meleeStaminaDamage > 0f)) return;
            GripForward.Send(proxy, GripForward.FromAttack(__instance, false));
        }

        // ---------------- charge attacks of the generic attack module ----------------

        private static readonly AccessTools.FieldRef<DenizenAttackModule_Basic, bool> ModuleHasHit =
            AccessTools.FieldRefAccess<DenizenAttackModule_Basic, bool>("hasHit");
        private static readonly AccessTools.FieldRef<DenizenAttackModule_Basic, DenizenAttackModule_Basic.AttackClass> ModuleCurrent =
            AccessTools.FieldRefAccess<DenizenAttackModule_Basic, DenizenAttackModule_Basic.AttackClass>("currentAttack");

        [HarmonyPatch(typeof(DenizenAttackModule_Basic), nameof(DenizenAttackModule_Basic.OnCollisionEnter))]
        [HarmonyPrefix]
        private static void ChargePrefix(DenizenAttackModule_Basic __instance, out bool __state)
        {
            __state = Net.Active && __instance != null && ModuleHasHit(__instance);
        }

        [HarmonyPatch(typeof(DenizenAttackModule_Basic), nameof(DenizenAttackModule_Basic.OnCollisionEnter))]
        [HarmonyPostfix]
        private static void ChargePostfix(DenizenAttackModule_Basic __instance, Collision __0, bool __state)
        {
            if (!Net.Active || __instance == null || __state || __0 == null || !ModuleHasHit(__instance)) return;
            var a = ModuleCurrent(__instance);
            if (a == null || (!a.meleeAttackDropHang && !(a.meleeStaminaDamage > 0f))) return;
            var proxy = GripForward.Proxy(GameEntity.GetGameEntity(__0.gameObject));
            if (proxy != null) GripForward.Send(proxy, GripForward.FromAttack(a, true));
        }

        // ---------------- DEN_BasicFlier melee dive ----------------

        private static readonly AccessTools.FieldRef<DEN_BasicFlier, bool> FlierHasHit = AccessTools.FieldRefAccess<DEN_BasicFlier, bool>("hasHit");

        [HarmonyPatch(typeof(DEN_BasicFlier), "OnCollisionEnter")]
        [HarmonyPrefix]
        private static void FlierPrefix(DEN_BasicFlier __instance, out bool __state)
        {
            __state = Net.Active && __instance != null && FlierHasHit(__instance);
        }

        [HarmonyPatch(typeof(DEN_BasicFlier), "OnCollisionEnter")]
        [HarmonyPostfix]
        private static void FlierPostfix(DEN_BasicFlier __instance, Collision __0, bool __state)
        {
            if (!Net.Active || __instance == null || __state || __0 == null || !__instance.meleeAttackDropHang) return;
            if (!FlierHasHit(__instance) || EntityNet.IsPuppet(__instance)) return;
            var proxy = GripForward.Proxy(GameEntity.GetGameEntity(__0.gameObject));
            if (proxy != null) GripForward.Send(proxy, GripForward.Drop(0.1f));
        }

        // ---------------- DEN_Drone charge: vanilla would NRE on a proxy (Player tag, no ENT_Player) ----------------

        private static readonly FieldInfo DroneMoveState = AccessTools.Field(typeof(DEN_Drone), "moveState");

        [HarmonyPatch(typeof(DEN_Drone), "OnCollisionEnter")]
        [HarmonyPrefix]
        private static void DronePrefix(DEN_Drone __instance, Collision __0, out (ObjectTagger tagger, int index) __state)
        {
            __state = (null, -1);
            if (!Net.Active || __instance == null || __0 == null || DroneMoveState == null || EntityNet.IsPuppet(__instance)) return;
            try
            {
                if (DroneMoveState.GetValue(__instance)?.ToString() != "charging") return;
                var go = __0.gameObject;
                var tagger = go.GetComponent<ObjectTagger>();
                var proxy = GripForward.Proxy(go.GetComponent<GameEntity>());
                if (tagger == null || proxy == null || tagger.tags == null || !tagger.HasTag("Entity")) return;
                int i = tagger.tags.IndexOf("Player");
                if (i < 0) return;
                tagger.tags.RemoveAt(i); // vanilla skips GetComponent<ENT_Player>().DropHang for this one call
                __state = (tagger, i);
                GripForward.Send(proxy, GripForward.Drop(0.1f));
            }
            catch (Exception e) { CtLog.Debug("[Entities] drone charge: " + e.Message); }
        }

        [HarmonyPatch(typeof(DEN_Drone), "OnCollisionEnter")]
        [HarmonyFinalizer]
        private static void DroneFinalizer((ObjectTagger tagger, int index) __state)
        {
            var t = __state.tagger;
            if (t == null || t.tags == null || t.tags.Contains("Player")) return;
            t.tags.Insert(Mathf.Clamp(__state.index, 0, t.tags.Count), "Player");
        }

        // ---------------- barnacle tongue hit ----------------

        private static readonly AccessTools.FieldRef<Barnacle_Tongue_Basic, GameEntity> TongueGrabbed =
            AccessTools.FieldRefAccess<Barnacle_Tongue_Basic, GameEntity>("grabbedEntity");
        private static readonly FieldInfo TongueDropOnHit = AccessTools.Field(typeof(Barnacle_Tongue_Basic), "dropPlayerOnHit");

        [HarmonyPatch(typeof(Barnacle_Tongue_Basic), "ScanForHitEntity")]
        [HarmonyPrefix]
        private static void TonguePrefix(Barnacle_Tongue_Basic __instance, out GameEntity __state)
        {
            __state = Net.Active && __instance != null ? TongueGrabbed(__instance) : null;
        }

        [HarmonyPatch(typeof(Barnacle_Tongue_Basic), "ScanForHitEntity")]
        [HarmonyPostfix]
        private static void TonguePostfix(Barnacle_Tongue_Basic __instance, GameEntity __state)
        {
            if (!Net.Active || __instance == null) return;
            var ge = TongueGrabbed(__instance);
            if (ge == null || ge == __state) return;
            var proxy = GripForward.Proxy(ge);
            if (proxy == null || !(TongueDropOnHit?.GetValue(__instance) is bool drop) || !drop) return;
            GripForward.Send(proxy, GripForward.Drop(0.4f));
        }
    }
}
