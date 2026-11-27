using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using DarkMachine.AI;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    /// <summary>
    /// Target selection with N players.
    /// <list type="bullet">
    /// <item><c>AITargetComponent.CheckForTarget</c>: in a session the vanilla first-match scan is replaced by the same
    /// filters (scan mask, tags, ignore tags, defend target, dead, sight) picking the NEAREST valid candidate. Remote
    /// players are found through their proxies (same layer/tags as ENT_Player).</item>
    /// <item>Periodic re-evaluation (every <see cref="RetargetInterval"/> s): a denizen hunting player A switches to
    /// player B when B is visible and clearly closer. Vanilla targets are sticky until lost.</item>
    /// <item>DEN_Hunter: its <c>target</c> (set once in Start) follows the nearest living player.</item>
    /// </list>
    /// </summary>
    public static class Targeting
    {
        public const float RetargetInterval = 1.5f;
        /// <summary>Switch only if the new player is closer than this fraction of the current distance.</summary>
        public const float SwitchRatio = 0.7f;

        internal static readonly AccessTools.FieldRef<AITargetComponent, GameEntity> DefendTarget =
            AccessTools.FieldRefAccess<AITargetComponent, GameEntity>("defendTarget");
        internal static readonly AccessTools.FieldRef<AITargetComponent, Collider[]> Cache =
            AccessTools.FieldRefAccess<AITargetComponent, Collider[]>("sphereCastsCached");

        private static readonly Dictionary<GameEntity, float> _next = new Dictionary<GameEntity, float>();
        public static int Retargets;

        internal static bool Due(GameEntity e)
        {
            float now = Time.time;
            if (_next.TryGetValue(e, out var t) && now < t) return false;
            _next[e] = now + RetargetInterval + UnityEngine.Random.Range(0f, 0.3f);
            return true;
        }

        internal static void Clear() => _next.Clear();

        internal static void Gc()
        {
            List<GameEntity> dead = null;
            foreach (var k in _next.Keys) if (k == null) (dead ??= new List<GameEntity>()).Add(k);
            if (dead != null) foreach (var k in dead) _next.Remove(k);
        }

        /// <summary>Nearest-valid-candidate version of AITargetComponent.CheckForTarget.</summary>
        internal static void CheckForNearest(AITargetComponent tc, Vector3 pos, float scanRadius, AISightComponent sight, Transform self)
        {
            ref var buf = ref Cache(tc);
            if (buf == null) buf = new Collider[16];
            int num = Physics.OverlapSphereNonAlloc(pos, scanRadius, buf, tc.targetScanMask);
            if (num == buf.Length) Array.Resize(ref buf, buf.Length * 2);
            var defend = DefendTarget(tc);

            Transform bestT = null; ObjectTagger bestTag = null; GameEntity bestE = null;
            float bestD = float.MaxValue;
            var seen = new HashSet<Transform>();
            for (int i = 0; i < num; i++)
            {
                var col = buf[i];
                if (col == null) continue;
                Transform tr = col.transform;
                if (self != null && (tr == self || tr.IsChildOf(self))) continue;
                Hitbox hb = null;
                if (col.TryGetComponent<Hitbox>(out hb)) { var ge = hb.GetGameEntity(); if (ge != null) tr = ge.transform; }
                if (!seen.Add(tr)) continue;
                if (ProjectileSteering.SkipCandidate(self, tr)) continue;   // player-fired homing projectile: never a player
                if (!ObjectTagger.TagCheck(tr.gameObject, tc.targetScanTags, out var tagger) || tagger.HasTagInList(tc.targetIgnoreTags)) continue;
                if (defend != null && (!tr.TryGetComponent<AIGameEntity>(out var other) || other.targetComponent.target.targetEntity != defend)) continue;
                GameEntity ent = null;
                if (col.TryGetComponent<GameEntity>(out var c3)) { if (c3.dead) continue; ent = c3; }
                else if (hb != null) { var ge = hb.GetGameEntity(); if (ge == null || ge.dead) continue; ent = ge; }
                if (tagger.HasTag("Dead")) continue;
                float d = (tr.position - pos).sqrMagnitude;
                if (d >= bestD) continue;
                if (sight != null && !sight.CanSeeTarget(tr, true)) continue;
                bestD = d; bestT = tr; bestTag = tagger; bestE = ent;
            }
            if (bestT == null) return;
            if (!tc.HasTarget()) tc._OnTargetFound?.Invoke();
            tc.target.targetEntity = bestE;
            tc.target.targetTagger = bestTag;
            tc.target.targetTransform = bestT;
        }

        /// <summary>Re-evaluate a current player target against the other living players.</summary>
        internal static void Retarget(AIGameEntity ai)
        {
            if (ai == null || ai.dead || ai.targetComponent == null || ai.sight == null) return;
            var cur = ai.targetComponent.target?.targetTransform;
            if (cur == null) return;
            var curP = AIPlayer.ForTransform(cur);
            if (curP == null) return; // hunting a non-player (another denizen, bait...): leave it
            if (!Due(ai)) return;
            Vector3 pos = ai.transform.position;
            float curD = curP.Alive ? Vector3.Distance(pos, cur.position) : float.MaxValue;
            NetPlayer best = null; float bestD = curD * SwitchRatio;
            var all = PlayerRegistry.All;
            for (int i = 0; i < all.Count; i++)
            {
                var p = all[i];
                if (p == curP || !p.Alive || p.TargetObject == null) continue;
                float d = Vector3.Distance(pos, p.Position);
                if (d >= bestD || d > ai.sight.sightDistance) continue;
                if (!ai.sight.CanSeeTarget(p.TargetObject.transform, true)) continue;
                best = p; bestD = d;
            }
            if (best == null) return;
            ai.targetComponent.SetTarget(best.TargetObject.transform);
            ai.target = best.TargetObject.transform;
            Retargets++;
        }
    }

    [HarmonyPatch(typeof(AITargetComponent), nameof(AITargetComponent.CheckForTarget))]
    internal static class CheckForTargetPatch
    {
        private static bool Prefix(AITargetComponent __instance, Vector3 __0, float __1, AISightComponent __2, Transform __3)
        {
            if (!Net.Active || PlayerRegistry.All.Count < 2) return true;
            try { Targeting.CheckForNearest(__instance, __0, __1, __2, __3); return false; }
            catch (Exception e) { CtLog.Debug("[Entities] CheckForTarget: " + e.Message); return true; }
        }
    }

    /// <summary>Periodic re-evaluation after the vanilla sticky target check (authority only).</summary>
    [HarmonyPatch]
    internal static class RetargetPatch
    {
        private static IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(DEN_BasicDenizen), nameof(DEN_BasicDenizen.TargetCheck));
            var t = AccessTools.Method(typeof(DEN_Turret), "TargetCheck");
            if (t != null) yield return t;
        }

        private static void Postfix(AIGameEntity __instance)
        {
            if (!Net.Active || PlayerRegistry.All.Count < 2) return;
            var net = EntityNet.Of(__instance);
            if (net != null && !net.HasAuthority) return;
            if (net == null && !Net.IsHost) return;
            try { Targeting.Retarget(__instance); } catch (Exception e) { CtLog.Debug("[Entities] retarget: " + e.Message); }
        }
    }

    /// <summary>DEN_Hunter chases the nearest living player (vanilla binds target to the local player in Start).</summary>
    [HarmonyPatch(typeof(DEN_Hunter), nameof(DEN_Hunter.Update))]
    internal static class HunterTargetPatch
    {
        private static void Prefix(DEN_Hunter __instance)
        {
            if (!Net.Active || __instance == null || __instance.dead) return;
            var net = EntityNet.Of(__instance);
            if (net != null ? !net.HasAuthority : !Net.IsHost) return;
            if (!Targeting.Due(__instance)) return;
            var cur = AIPlayer.ForTransform(__instance.target);
            var n = PlayerRegistry.NearestAlive(__instance.transform.position);
            if (n == null || n.TargetObject == null || n == cur) return;
            if (cur != null && cur.Alive)
            {
                float dc = Vector3.Distance(__instance.transform.position, cur.Position);
                float dn = Vector3.Distance(__instance.transform.position, n.Position);
                if (dn > dc * Targeting.SwitchRatio) return;
            }
            __instance.target = n.TargetObject.transform;
            __instance.WipeTrackPositions();
            Targeting.Retargets++;
        }
    }
}
