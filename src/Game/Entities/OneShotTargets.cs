using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    /// <summary>
    /// Brains that pick "the player" once and never look again (host-dead audit).
    /// <list type="bullet">
    /// <item><c>DEN_Pseudopod.Start</c> (<c>SetTarget(GetPlayer().transform)</c>) and <c>DEN_SimpleChaseKiller.Start</c>
    /// (DEN_Tracker...; <c>target = playerObject.transform</c>) bind the target once. In a session that is whoever was
    /// nearest at spawn, typically the host; once that player died the creature kept chasing the dead body (a dead host's
    /// body follows the spectated teammate with its collider off, so sight checks fail and it never reaches anybody).
    /// Like DEN_Hunter (<see cref="HunterTargetPatch"/>), the authority now re-picks the nearest living player every
    /// <see cref="Targeting.RetargetInterval"/> s: always when the current target is dead or gone, otherwise only when
    /// another player is clearly closer.</item>
    /// <item><c>DEN_Tracker.UpdateFulfilled</c> strikes <c>ENT_Player.GetPlayer()</c> (an ENT_Player local, kept vanilla by
    /// the AIPlayer rewriter) after stalking its <c>target</c>: with a remote target it hit the host (or nobody, the host
    /// being dead) and then ran away. The strike now lands on the stalked player.</item>
    /// </list>
    /// </summary>
    [HarmonyPatch]
    internal static class OneShotTargetPatch
    {
        private static readonly Dictionary<Type, FieldInfo> _trackQueues = new Dictionary<Type, FieldInfo>();

        private static IEnumerable<MethodBase> TargetMethods()
        {
            foreach (var t in new[] { typeof(DEN_Pseudopod), typeof(DEN_SimpleChaseKiller) })
            {
                var m = EntityFamilies.Declared(t, "Update");
                if (m != null) yield return m;
                else CtLog.Warn($"[Entities] one-shot target: {t.Name}.Update not found");
            }
        }

        private static void Prefix(AIGameEntity __instance)
        {
            if (!Net.Active || __instance == null || __instance.dead || PlayerRegistry.All.Count < 2) return;
            var net = EntityNet.Of(__instance);
            if (net != null ? !net.HasAuthority : !Net.IsHost) return;
            try { Retarget(__instance); } catch (Exception e) { CtLog.Debug("[Entities] one-shot retarget: " + e.Message); }
        }

        internal static void Retarget(AIGameEntity ai)
        {
            var curT = ai.target;
            var cur = AIPlayer.ForTransform(curT);
            if (cur == null && curT != null) return; // hunting something that is not a player
            bool lost = cur == null || !cur.Alive || cur.TargetObject == null;
            if (!lost && !Targeting.Due(ai)) return;
            var pos = ai.transform.position;
            var n = PlayerRegistry.NearestAlive(pos);
            if (n == null || n == cur || n.TargetObject == null) return;
            if (!lost && Vector3.Distance(pos, n.Position) > Vector3.Distance(pos, cur.Position) * Targeting.SwitchRatio) return;
            ai.SetTarget(n.TargetObject.transform);
            ClearTrack(ai);
            Targeting.Retargets++;
            CtLog.Debug($"[Entities] {ai.name} now targets {n} (was {(cur != null ? cur.ToString() : "nobody")})");
        }

        /// <summary>DEN_SimpleChaseKiller follows a queue of the old target's positions: start fresh.</summary>
        private static void ClearTrack(AIGameEntity ai)
        {
            var t = ai.GetType();
            FieldInfo f;
            lock (_trackQueues)
            {
                if (!_trackQueues.TryGetValue(t, out f)) { f = AccessTools.Field(t, "playerTrackPositions"); _trackQueues[t] = f; }
            }
            var q = f?.GetValue(ai);
            q?.GetType().GetMethod("Clear", Type.EmptyTypes)?.Invoke(q, null);
        }
    }

    /// <summary>DEN_Tracker.UpdateFulfilled: the strike goes to the stalked player (see <see cref="OneShotTargetPatch"/>).</summary>
    [HarmonyPatch(typeof(DEN_Tracker), "UpdateFulfilled")]
    internal static class TrackerStrikePatch
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var list = instructions.ToList();
            var helper = AccessTools.Method(typeof(TrackerStrikePatch), nameof(Strike));
            int n = 0;
            for (int i = 0; i < list.Count; i++)
            {
                var ci = list[i];
                if ((ci.opcode == OpCodes.Callvirt || ci.opcode == OpCodes.Call) && ci.operand is MethodInfo m && m.Name == "Damage" &&
                    m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(Damageable.DamageInfo) &&
                    typeof(GameEntity).IsAssignableFrom(m.DeclaringType))
                {
                    // stack: victim, info -> victim, info, this -> Strike(victim, info, this)
                    list[i] = new CodeInstruction(OpCodes.Call, helper);
                    var self = new CodeInstruction(OpCodes.Ldarg_0);
                    self.MoveLabelsFrom(ci); self.MoveBlocksFrom(ci);
                    list.Insert(i, self);
                    i++;
                    n++;
                }
            }
            if (n != 1) CtLog.Warn($"[Entities] TrackerStrike: expected 1 Damage call in DEN_Tracker.UpdateFulfilled, found {n}");
            return list;
        }

        public static bool Strike(GameEntity victim, Damageable.DamageInfo info, DEN_Tracker self)
        {
            if (Net.Active && self != null && info != null)
            {
                var p = AIPlayer.ForTransform(self.target);
                if (p != null && p.Alive && p.Entity != null && p.Entity != victim)
                {
                    float f = info.force.magnitude;
                    info.force = (p.Entity.transform.position - self.transform.position).normalized * f;
                    victim = p.Entity;
                    CtLog.Debug($"[Entities] tracker strike on {p}");
                }
            }
            return victim != null && victim.Damage(info);
        }
    }
}
