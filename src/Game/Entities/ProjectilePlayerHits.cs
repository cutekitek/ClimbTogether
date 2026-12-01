using System;
using System.Collections.Generic;
using ClimbTogether.Game.Players;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    /// <summary>
    /// Thrown things never embed in a player (play-test: "thrown pipes / rebar get stuck inside the player's model").
    /// <para>Vanilla projectiles (<c>Projectile.ProjectilePhysics</c> → <c>CollisionCheck</c>, a per-frame SphereCast
    /// against <c>hitMask</c>, triggers included) stick into whatever they hit: <c>OnCollisionHit</c> →
    /// <c>CreateHitEffect</c> spawns the hit effect (for the rebar family the embedded, climbable rebar) and attaches it
    /// by <c>hitType</c> (locationParent = <c>UT_SoftParent</c> on the hit collider), <c>ParentHitItem</c> places a clone
    /// of the thrown item there, <c>Projectile_ReturnRebar.CreateHitEffect</c> soft-parents the rebar. The only
    /// exclusions are the hit mask, <c>ignoreObjects</c> (the thrower's root) and a ricochet. Vanilla keeps players out
    /// through the masks (no rebar mask has the "Player" layer), but since 0.3.8 every remote player carries a
    /// <see cref="PlayerGrabBody"/>: a trigger capsule on "Interactable No Collide", which the masks of Item_Rebar,
    /// _Bone, _Holiday, _Explosive and the rope rebars contain (dev action <c>throwscan</c>). A rebar thrown at a
    /// teammate hit that capsule and its embedded rebar was soft-parented to it: stuck inside the teammate's body,
    /// following them around. Other cases covered: a remote player's <see cref="RemotePlayerProxy"/> capsule (tagged
    /// "Player": <c>UT_SoftParent.Initialize</c> would swap that parent for the LOCAL player's camera) and the local
    /// player's own colliders (a replica of a teammate's throw only ignores the thrower's proxy).</para>
    /// <para>Fix: <c>RicochetCheck</c> (the base and the Projectile_ReturnRebar / Projectile_Boomerang overrides; it runs
    /// before the hit interactions and a true result skips <c>OnCollisionHit</c>) treats any player collider as a bounce:
    /// the hit still counts (damage / knock-off through <c>HitInteractions</c> and the proxy forwarding), the projectile
    /// is put back where it was before this step, reflected with most of its speed taken off (a returning rebar or
    /// boomerang keeps flying home), and that player's colliders are ignored for the rest of its flight. So it bounces
    /// off and drops, then embeds in the floor or wall it lands on, on every machine. Every other projectile passes
    /// through a grab body as if it were not there (it is a grab helper, not the body: hits on the player go to the
    /// proxy as before), and a grab body never gets hit interactions.</para>
    /// </summary>
    internal static class ProjectilePlayerHits
    {
        public static int Bounces, ReplicaBounces;
        private static float _nextLog;

        private static readonly AccessTools.FieldRef<Projectile, Vector3> Velocity = AccessTools.FieldRefAccess<Projectile, Vector3>("velocity");
        private static readonly AccessTools.FieldRef<Projectile, List<GameObject>> IgnoreObjects = AccessTools.FieldRefAccess<Projectile, List<GameObject>>("ignoreObjects");

        /// <summary>Speed kept by a projectile bouncing off a player.</summary>
        public const float BounceKeep = 0.3f;

        /// <summary>The player (local, a remote proxy or grab body) a collider belongs to; null if none.</summary>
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

        /// <summary>
        /// A player's projectile that leaves something where it hits: a hit effect attached to the hit collider (hit type
        /// parent / locationParent / soft parent: the rebar family's embedded rebar), an item as hit effect, a projectile that
        /// is not destroyed on hit, a return rebar or boomerang. Enemy projectiles and players' bullets (hit type none /
        /// pierce) keep the vanilla behaviour.
        /// </summary>
        internal static bool IsSticking(Projectile p)
        {
            var src = SourceEntity(p);
            bool fromPlayer = src is ENT_Player || src is RemotePlayerProxy;
            if (!fromPlayer) return false;
            var ht = p.hitType;
            bool attaches = ht != Projectile.HitType.none && ht != Projectile.HitType.pierce && ht != Projectile.HitType.ignore;
            return attaches || p is Projectile_ReturnRebar || p is Projectile_Boomerang || HitItem(p) != null || !p.destroyOnHit || p.softParentProjectileOnHit;
        }

        /// <summary>RicochetCheck prefix: true = run vanilla.</summary>
        internal static bool BeforeRicochet(Projectile p, in RaycastHit hit, ref bool result)
        {
            if (!Net.Active || p == null || !Interact.Items.FixesOn) return true;
            if (_lastP == p && _lastFrame == Time.frameCount) { result = true; return false; }   // an override calling base
            string who = PlayerOf(hit.collider, out var root);
            if (who == null) return true;
            bool sticking = IsSticking(p);
            if (!sticking)
            {
                // anything else keeps the vanilla behaviour on players, but the grab body is not a body: pass through it
                if (!IsGrabBody(hit.collider)) return true;
                IgnoreObjects(p)?.Add(hit.collider.gameObject);
                GrabBodyPassThroughs++;
                result = true;
                return false;
            }
            _lastP = p; _lastFrame = Time.frameCount;

            // never hit this player again during this flight (every collider of the player: body, proxy, grab body)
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
                // back to where it was before this step: never left inside the body
                p.transform.position = p.lastPos;
            }
            bool replica = p.GetComponent<ProjectileReplica>() != null;
            if (replica) ReplicaBounces++; else Bounces++;
            if (Time.unscaledTime >= _nextLog)
            {
                _nextLog = Time.unscaledTime + 1f;
                CtLog.Info($"[Entities] projectile {p.name}{(replica ? " (replica)" : "")} hit {who} ({hit.collider.name}): {(returning ? "passes on home" : "bounced off")}, not embedded");
            }
            result = true;   // skips OnCollisionHit (no parenting / hit item / soft parent); HitInteractions still runs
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

    /// <summary>
    /// A hit on a <see cref="PlayerGrabBody"/> (the grab helper capsule, tagged "Handhold") has no interactions: it is not
    /// the player (that is the proxy) and not a world handhold.
    /// </summary>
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
