using System;
using System.Collections.Generic;
using ClimbTogether.Game.Players;
using ClimbTogether.Game.Players.Chained;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    internal static class ProjectilePlayerHits
    {
        public static int Bounces, ReplicaBounces;
        private static float _nextLog;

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

        private static readonly AccessTools.FieldRef<Projectile, Item> HitItem = AccessTools.FieldRefAccess<Projectile, Item>("hitItem");

        private static Projectile _lastP;
        private static int _lastFrame;

        internal static bool IsSticking(Projectile p)
        {
            var src = GameFields.ProjectileSource(p);
            bool fromPlayer = src is ENT_Player || src is RemotePlayerProxy;
            if (!fromPlayer) return false;
            var ht = p.hitType;
            bool attaches = ht != Projectile.HitType.none && ht != Projectile.HitType.pierce && ht != Projectile.HitType.ignore;
            return attaches || p is Projectile_ReturnRebar || p is Projectile_Boomerang || HitItem(p) != null || !p.destroyOnHit || p.softParentProjectileOnHit;
        }

        private static bool HitsProxies(Projectile p)
        {
            var player = ENT_Player.playerObject;
            return player != null && (p.hitMask.value & (1 << player.gameObject.layer)) != 0;
        }

        private static Projectile _impact;
        private static Vector3 _impactVelocity;

        internal static bool TakeImpact(Projectile p, out Vector3 velocity)
        {
            velocity = _impactVelocity;
            bool mine = _impact == p && _lastFrame == Time.frameCount;
            _impact = null;
            return mine;
        }

        internal static byte PeerOf(GameObject root)
        {
            var proxy = root.GetComponent<RemotePlayerProxy>();
            if (proxy != null) return proxy.OwnerPeer;
            var body = root.GetComponent<PlayerGrabBody>();
            return body != null ? body.Peer : Net.LocalPeer;
        }

        private static void IgnoreCollider(Projectile p, GameObject go)
        {
            var ignore = IgnoreObjects(p);
            if (ignore != null && go != null && !ignore.Contains(go)) ignore.Add(go);
        }

        private static void IgnoreRoot(Projectile p, GameObject root)
        {
            if (root == null) return;
            IgnoreCollider(p, root);
            foreach (var c in root.GetComponentsInChildren<Collider>(true)) IgnoreCollider(p, c.gameObject);
        }

        internal static void IgnorePlayer(Projectile p, byte peer)
        {
            if (PlayerGrab.Bodies.TryGetValue(peer, out var body) && body != null) IgnoreRoot(p, body.gameObject);
            var player = PlayerRegistry.Get(peer);
            if (player == null) return;
            if (player.Entity != null) IgnoreRoot(p, player.Entity.gameObject);
            IgnoreCollider(p, player.TargetObject);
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
                if (Pvp.Hits(p) && !HitsProxies(p)) { result = false; return false; }
                IgnoreObjects(p)?.Add(hit.collider.gameObject);
                GrabBodyPassThroughs++;
                result = true;
                return false;
            }
            _lastP = p; _lastFrame = Time.frameCount;

            byte peer = PeerOf(root);
            IgnoreCollider(p, hit.collider.gameObject);
            IgnoreRoot(p, root);
            IgnorePlayer(p, peer);
            result = true;
            if (p.GetComponent<ProjectileReplica>() != null) return false;

            bool returning = (p is Projectile_ReturnRebar rr && rr.returning) || (p is Projectile_Boomerang b && b.returning);
            if (!returning)
            {
                var v = GameFields.ProjectileVelocity(p);
                _impact = p; _impactVelocity = v;
                Vector3 n = hit.normal.sqrMagnitude > 0.5f ? hit.normal : -v.normalized;
                if (Vector3.Dot(v, n) < 0f) v = Vector3.Reflect(v, n);
                GameFields.ProjectileVelocity(p) = v * BounceKeep;
                p.transform.position = p.lastPos;
                ProjectileSync.OnBounced(p, peer);
            }
            Bounces++;
            if (Time.unscaledTime >= _nextLog)
            {
                _nextLog = Time.unscaledTime + 1f;
                CtLog.Info($"[Entities] projectile {p.name} hit {who} ({hit.collider.name}): {(returning ? "passes on home" : "bounced off")}, not embedded");
            }
            return false;
        }

        private static readonly RaycastHit[] _behind = new RaycastHit[16];

        private static bool Ignored(List<GameObject> ignore, Collider c)
        {
            if (ignore.Contains(c.gameObject)) return true;
            var hitbox = c.GetComponent<Hitbox>();
            var entity = hitbox != null ? hitbox.GetGameEntity() : null;
            return entity != null && ignore.Contains(entity.gameObject);
        }

        internal static void SkipIgnoredBodies(Projectile p)
        {
            if (!Net.Active || p.GetComponent<ProjectileReplica>() == null) return;
            var ignore = IgnoreObjects(p);
            if (ignore == null || ignore.Count == 0) return;
            Vector3 step = p.transform.position - p.lastPos;
            float length = step.magnitude;
            if (length < 1e-4f) return;
            Vector3 dir = step / length;
            if (!Physics.SphereCast(p.lastPos, p.hitRadius, dir, out var first, length, p.hitMask) || !Ignored(ignore, first.collider)) return;
            int n = Physics.SphereCastNonAlloc(p.lastPos, p.hitRadius, dir, _behind, length, p.hitMask);
            float nearest = float.MaxValue;
            for (int i = 0; i < n; i++)
                if (_behind[i].distance > 0f && _behind[i].distance < nearest && !Ignored(ignore, _behind[i].collider)) nearest = _behind[i].distance;
            if (nearest < float.MaxValue) p.lastPos += dir * Mathf.Max(0f, nearest - 0.01f);
        }

        public static int RopePasses;

        internal static bool PassRope(Projectile p)
        {
            if (!ChainHold.Any) return false;
            Vector3 step = p.transform.position - p.lastPos;
            float length = step.magnitude;
            if (length < 1e-4f || !Physics.SphereCast(p.lastPos, p.hitRadius, step / length, out var first, length, p.hitMask) || !IsRope(first.collider)) return false;
            RopePasses++;
            ChainHold.Hide();
            return true;
        }

        private static bool IsRope(Collider c) => c.TryGetComponent<ChainHold>(out _);

        public static int GrabBodyPassThroughs, GrabBodyHitsSkipped;

        internal static bool IsGrabBody(Collider c) => c != null && c.GetComponentInParent<PlayerGrabBody>() != null;

        public static string Describe() => $"projectile player bounces {Bounces} (replicas {ReplicaBounces}), grab-body pass-throughs {GrabBodyPassThroughs}, grab-body hit interactions skipped {GrabBodyHitsSkipped}, rope passes {RopePasses}";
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

    [HarmonyPatch(typeof(Projectile), "CollisionCheck")]
    internal static class ProjectileIgnoredBodyPatch
    {
        private static void Prefix(Projectile __instance, out bool __state)
        {
            __state = false;
            try
            {
                ProjectilePlayerHits.SkipIgnoredBodies(__instance);
                __state = ProjectilePlayerHits.PassRope(__instance);
            }
            catch (Exception e) { CtLog.Debug("[Entities] projectile ignored body: " + e.Message); }
        }

        private static Exception Finalizer(Exception __exception, bool __state)
        {
            if (__state) ChainHold.Show();
            return __exception;
        }
    }

    [HarmonyPatch(typeof(Projectile), "HitInteractions")]
    internal static class ProjectileGrabBodyHitPatch
    {
        [HarmonyPriority(Priority.First)]
        private static bool Prefix(Projectile __instance, ref RaycastHit __0, ref bool __3)
        {
            if (!Net.Active || !Interact.Items.FixesOn || !ProjectilePlayerHits.IsGrabBody(__0.collider) || Pvp.Hits(__instance)) return true;
            __3 = false;
            ProjectilePlayerHits.GrabBodyHitsSkipped++;
            return false;
        }
    }
}
