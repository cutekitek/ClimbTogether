using System;
using System.Collections.Generic;
using ClimbTogether.Game.Players;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    internal static class ProjectilePlayerHits
    {
        public static int Bounces, ReplicaBounces;
        private static float _nextLog;

        private static readonly AccessTools.FieldRef<Projectile, Vector3> Velocity = AccessTools.FieldRefAccess<Projectile, Vector3>("velocity");
        private static readonly AccessTools.FieldRef<Projectile, List<GameObject>> IgnoreObjects = AccessTools.FieldRefAccess<Projectile, List<GameObject>>("ignoreObjects");

        public const float BounceKeep = 0.3f;

        internal static string PlayerOf(Collider c, out GameObject root)
        {
            root = null;
            if (c == null) return null;
            var t = c.transform;
            var local = ENT_Player.playerObject;
            if (local != null && (t == local.transform || t.IsChildOf(local.transform))) { root = local.gameObject; return "local player"; }
            var proxy = t.GetComponentInParent<RemotePlayerProxy>();
            if (proxy != null) { root = proxy.gameObject; return "proxy #" + proxy.OwnerPeer; }
            var body = t.GetComponentInParent<PlayerGrabBody>();
            if (body != null) { root = body.gameObject; return "grab body #" + body.Peer; }
            var ent = t.GetComponentInParent<ENT_Player>();
            if (ent != null) { root = ent.gameObject; return "player"; }
            return null;
        }

        private static readonly AccessTools.FieldRef<Projectile, GameEntity> SourceEntity = AccessTools.FieldRefAccess<Projectile, GameEntity>("sourceEntity");
        private static readonly AccessTools.FieldRef<Projectile, Item> HitItem = AccessTools.FieldRefAccess<Projectile, Item>("hitItem");

        private static Projectile _lastP;
        private static int _lastFrame;

        internal static bool IsSticking(Projectile p)
        {
            var src = SourceEntity(p);
            bool fromPlayer = src is ENT_Player || src is RemotePlayerProxy;
            if (!fromPlayer) return false;
            var ht = p.hitType;
            bool attaches = ht != Projectile.HitType.none && ht != Projectile.HitType.pierce && ht != Projectile.HitType.ignore;
            return attaches || p is Projectile_ReturnRebar || p is Projectile_Boomerang || HitItem(p) != null || !p.destroyOnHit || p.softParentProjectileOnHit;
        }

        internal static bool BeforeRicochet(Projectile p, in RaycastHit hit, ref bool result)
        {
            if (!Net.Active || p == null || !Interact.Items.FixesOn) return true;
            if (_lastP == p && _lastFrame == Time.frameCount) { result = true; return false; }
            string who = PlayerOf(hit.collider, out var root);
            if (who == null) return true;
            bool sticking = IsSticking(p);
            if (!sticking)
            {
                if (!IsGrabBody(hit.collider)) return true;
                IgnoreObjects(p)?.Add(hit.collider.gameObject);
                GrabBodyPassThroughs++;
                result = true;
                return false;
            }
            _lastP = p; _lastFrame = Time.frameCount;

            var ignore = IgnoreObjects(p);
            if (ignore != null)
            {
                void Add(GameObject g) { if (g != null && !ignore.Contains(g)) ignore.Add(g); }
                Add(hit.collider.gameObject);
                Add(root);
                if (root != null)
                {
                    var proxy = root.GetComponent<RemotePlayerProxy>();
                    var bodyComp = root.GetComponent<PlayerGrabBody>();
                    byte peer = proxy != null ? proxy.OwnerPeer : bodyComp != null ? bodyComp.Peer : NetConst.InvalidPeer;
                    if (peer != NetConst.InvalidPeer)
                    {
                        if (PlayerGrab.Bodies.TryGetValue(peer, out var gb) && gb != null) Add(gb.gameObject);
                        var np = PlayerRegistry.Get(peer);
                        if (np?.TargetObject != null) Add(np.TargetObject);
                    }
                    foreach (var c in root.GetComponentsInChildren<Collider>(true)) Add(c.gameObject);
                }
            }

            bool returning = (p is Projectile_ReturnRebar rr && rr.returning) || (p is Projectile_Boomerang b && b.returning);
            if (!returning)
            {
                var v = Velocity(p);
                Vector3 n = hit.normal.sqrMagnitude > 0.5f ? hit.normal : -v.normalized;
                if (Vector3.Dot(v, n) < 0f) v = Vector3.Reflect(v, n);
                Velocity(p) = v * BounceKeep;
                p.transform.position = p.lastPos;
            }
            bool replica = p.GetComponent<ProjectileReplica>() != null;
            if (replica) ReplicaBounces++; else Bounces++;
            if (Time.unscaledTime >= _nextLog)
            {
                _nextLog = Time.unscaledTime + 1f;
                CtLog.Info($"[Entities] projectile {p.name}{(replica ? " (replica)" : "")} hit {who} ({hit.collider.name}): {(returning ? "passes on home" : "bounced off")}, not embedded");
            }
            result = true;
            return false;
        }

        public static int GrabBodyPassThroughs, GrabBodyHitsSkipped;

        internal static bool IsGrabBody(Collider c) => c != null && c.GetComponentInParent<PlayerGrabBody>() != null;

        public static string Describe() => $"projectile player bounces {Bounces} (replicas {ReplicaBounces}), grab-body pass-throughs {GrabBodyPassThroughs}, grab-body hit interactions skipped {GrabBodyHitsSkipped}";
    }

    [HarmonyPatch]
    internal static class ProjectilePlayerHitPatches
    {
        private static IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            foreach (var t in new[] { typeof(Projectile), typeof(Projectile_ReturnRebar), typeof(Projectile_Boomerang) })
            {
                var m = AccessTools.DeclaredMethod(t, "RicochetCheck");
                if (m != null) yield return m;
            }
        }

        private static bool Prefix(Projectile __instance, RaycastHit __0, ref bool __result)
        {
            try { return ProjectilePlayerHits.BeforeRicochet(__instance, __0, ref __result); }
            catch (Exception e) { CtLog.Debug("[Entities] projectile player hit: " + e.Message); return true; }
        }
    }

    [HarmonyPatch(typeof(Projectile), "HitInteractions")]
    internal static class ProjectileGrabBodyHitPatch
    {
        [HarmonyPriority(Priority.First)]
        private static bool Prefix(ref RaycastHit __0, ref bool __3)
        {
            if (!Net.Active || !Interact.Items.FixesOn || !ProjectilePlayerHits.IsGrabBody(__0.collider)) return true;
            __3 = false;
            ProjectilePlayerHits.GrabBodyHitsSkipped++;
            return false;
        }
    }
}
