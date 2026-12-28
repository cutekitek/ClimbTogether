using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using DarkMachine.AI;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    public static class Targeting
    {
        public const float RetargetInterval = 1.5f;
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

        private static readonly HashSet<Transform> _seen = new HashSet<Transform>();

        internal static bool Sees(AISightComponent sight, Transform target)
        {
            if (sight == null || target == null || sight.eyeObject == null || !sight.active || CL_GameManager.noTarget) return false;
            if (sight.canAlwaysSeeTarget) return true;
            if (!sight.IsPositionInVisionCone(target.position)) return false;
            float range = sight.sightDistance;
            if (target.TryGetComponent<GameEntity>(out var ge)) range *= Mathf.Lerp(1f, ge.GetVisibility(), sight.visibilityBlend);
            Vector3 eye = sight.eyeObject.position;
            bool backfaces = Physics.queriesHitBackfaces;
            if (sight.seeBackface) Physics.queriesHitBackfaces = true;
            bool hit = Physics.Raycast(eye, target.position - eye, out var info, range, sight.sightMask);
            Physics.queriesHitBackfaces = backfaces;
            if (!hit) return false;
            var tr = info.collider.transform;
            if (tr == target) return true;
            if (!info.collider.TryGetComponent<Hitbox>(out var hb)) return false;
            var owner = hb.GetGameEntity();
            return owner != null && owner.transform == target;
        }

        internal static void CheckForNearest(AITargetComponent tc, Vector3 pos, float scanRadius, AISightComponent sight, Transform self)
        {
            ref var buf = ref Cache(tc);
            if (buf == null) buf = new Collider[16];
            int num = Physics.OverlapSphereNonAlloc(pos, scanRadius, buf, tc.targetScanMask);
            if (num == buf.Length) Array.Resize(ref buf, buf.Length * 2);
            var defend = DefendTarget(tc);

            Transform bestT = null; ObjectTagger bestTag = null; GameEntity bestE = null;
            float bestD = float.MaxValue;
            var seen = _seen;
            seen.Clear();
            for (int i = 0; i < num; i++)
            {
                var col = buf[i];
                if (col == null) continue;
                Transform tr = col.transform;
                if (self != null && (tr == self || tr.IsChildOf(self))) continue;
                Hitbox hb = null;
                if (col.TryGetComponent<Hitbox>(out hb)) { var ge = hb.GetGameEntity(); if (ge != null) tr = ge.transform; }
                if (!seen.Add(tr)) continue;
                if (ProjectileSteering.SkipCandidate(self, tr)) continue;
                if (!ObjectTagger.TagCheck(tr.gameObject, tc.targetScanTags, out var tagger) || tagger.HasTagInList(tc.targetIgnoreTags)) continue;
                if (defend != null && (!tr.TryGetComponent<AIGameEntity>(out var other) || other.targetComponent.target.targetEntity != defend)) continue;
                GameEntity ent = null;
                if (col.TryGetComponent<GameEntity>(out var c3)) { if (c3.dead) continue; ent = c3; }
                else if (hb != null) { var ge = hb.GetGameEntity(); if (ge == null || ge.dead) continue; ent = ge; }
                if (tagger.HasTag("Dead")) continue;
                float d = (tr.position - pos).sqrMagnitude;
                if (d >= bestD) continue;
                if (sight != null && !sight.CanSeeTarget(tr)) continue;
                bestD = d; bestT = tr; bestTag = tagger; bestE = ent;
            }
            if (bestT == null) return;
            if (!tc.HasTarget()) tc._OnTargetFound?.Invoke();
            tc.target.targetEntity = bestE;
            tc.target.targetTagger = bestTag;
            tc.target.targetTransform = bestT;
        }

        internal static void Retarget(AIGameEntity ai)
        {
            if (ai == null || ai.dead || ai.targetComponent == null || ai.sight == null) return;
            var cur = ai.targetComponent.target?.targetTransform;
            if (cur == null) return;
            var curP = AIPlayer.ForTransform(cur);
            if (curP == null) return;
            if (curP.Targetable && !Due(ai)) return;
            Vector3 pos = ai.transform.position;
            float curD = curP.Targetable ? Vector3.Distance(pos, cur.position) : float.MaxValue;
            NetPlayer best = null; float bestD = curD * SwitchRatio;
            var all = PlayerRegistry.InRun;
            for (int i = 0; i < all.Count; i++)
            {
                var p = all[i];
                if (p == curP || !p.Targetable) continue;
                float d = Vector3.Distance(pos, p.Position);
                if (d >= bestD || d > ai.sight.sightDistance) continue;
                if (!Sees(ai.sight, p.TargetObject.transform)) continue;
                best = p; bestD = d;
            }
            if (best == null) return;
            ai.targetComponent.SetTarget(best.TargetObject.transform);
            ai.target = best.TargetObject.transform;
            ai.sight.SetTargetAsVisible(ai.target);
            Retargets++;
        }
    }

    [HarmonyPatch(typeof(AITargetComponent), nameof(AITargetComponent.CheckForTarget))]
    internal static class CheckForTargetPatch
    {
        private static bool Prefix(AITargetComponent __instance, Vector3 __0, float __1, AISightComponent __2, Transform __3)
        {
            if (!Net.Active || PlayerRegistry.InRun.Count < 2) return true;
            try { Targeting.CheckForNearest(__instance, __0, __1, __2, __3); return false; }
            catch (Exception e) { CtLog.Debug("[Entities] CheckForTarget: " + e.Message); return true; }
        }
    }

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
            if (!Net.Active || PlayerRegistry.InRun.Count < 2) return;
            var net = EntityNet.Of(__instance);
            if (net != null && !net.HasAuthority) return;
            if (net == null && !Net.IsHost) return;
            try { Targeting.Retarget(__instance); } catch (Exception e) { CtLog.Debug("[Entities] retarget: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(DEN_Hunter), nameof(DEN_Hunter.Update))]
    internal static class HunterTargetPatch
    {
        private static void Prefix(DEN_Hunter __instance)
        {
            if (!Net.Active || __instance == null || __instance.dead) return;
            var net = EntityNet.Of(__instance);
            if (net != null ? !net.HasAuthority : !Net.IsHost) return;
            var cur = AIPlayer.ForTransform(__instance.target);
            bool lost = cur == null || !cur.Targetable;
            if (!lost && !Targeting.Due(__instance)) return;
            var n = PlayerRegistry.NearestTargetable(__instance.transform.position);
            if (n == null || n == cur) return;
            if (!lost)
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
