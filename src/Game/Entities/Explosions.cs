using System;
using System.Collections.Generic;
using ClimbTogether.Game.Players;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    /// <summary>
    /// UT_Explosion (prefab component; <c>Explode()</c> runs from <c>Start</c>) in a session. Explosion prefabs are
    /// spawned locally by whatever produced them, so the same blast usually exists on several machines. Each local
    /// instance is classified, and damage is applied exactly once:
    /// <list type="bullet">
    /// <item><b>Owned</b> — spawned by this machine's authoritative copy: a projectile it fired and broadcast
    /// (<see cref="ProjectileOrigin"/>) or a kill drop of an entity it simulates. Full effect: the local player, remote
    /// players through their proxies (WS-D forwards damage/force to the owner), entities we simulate directly, puppet
    /// entities as DamageRequests to their authority.</item>
    /// <item><b>Echo</b> — presentation copy of a blast owned elsewhere: hit effect of a <see cref="ProjectileReplica"/>,
    /// or a kill drop replayed from <see cref="EntityKilledMsg"/>. Camera shake only (the prefab's particles and sound
    /// play anyway).</item>
    /// <item><b>Ambient</b> — anything else (world traps, scripted level explosions, local-only projectiles): assumed to
    /// happen on every peer, so each peer damages its own player and the entities it simulates; proxies and puppets
    /// are skipped (no forwarding, no double damage).</item>
    /// </list>
    /// UT_Explosion is unowned in the ownership table; this workstream (Entities) takes it.
    /// </summary>
    public static class Explosions
    {
        public enum Mode : byte { Ambient = 0, Owned = 1, Echo = 2 }

        private struct Zone { public Vector3 Pos; public float Time; public Mode Mode; }
        private static readonly List<Zone> _zones = new List<Zone>();
        private const float ZoneRadius = 1.5f, ZoneLifetime = 1.5f;

        public static int OwnedCount, EchoCount, AmbientCount;

        /// <summary>True while an Owned explosion runs: puppet hits are forwarded to their authority.</summary>
        [ThreadStatic] internal static bool ForwardingOwned;

        /// <summary>A projectile hit effect is about to be spawned at <paramref name="pos"/>.</summary>
        internal static void RegisterProjectileHit(Projectile p, Vector3 pos)
        {
            if (!Net.Active || p == null) return;
            Mode m;
            if (p.GetComponent<ProjectileReplica>() != null) m = Mode.Echo;
            else if (p.GetComponent<ProjectileOrigin>() != null) m = Mode.Owned;
            else return;
            Prune();
            _zones.Add(new Zone { Pos = pos, Time = Time.time, Mode = m });
        }

        internal static void MarkSpawned(GameObject go, Mode m)
        {
            if (go == null) return;
            var mk = go.GetComponent<ExplosionMark>() ?? go.AddComponent<ExplosionMark>();
            mk.Mode = m;
        }

        private static void Prune()
        {
            float now = Time.time;
            _zones.RemoveAll(z => now - z.Time > ZoneLifetime || now < z.Time);
        }

        public static Mode Classify(UT_Explosion ex)
        {
            if (ex == null) return Mode.Ambient;
            var mk = ex.GetComponentInParent<ExplosionMark>();
            if (mk != null) return mk.Mode;
            if (ex.GetComponentInParent<ProjectileReplica>() != null) return Mode.Echo;
            if (ex.GetComponentInParent<ProjectileOrigin>() != null) return Mode.Owned;
            Prune();
            Vector3 pos = ex.transform.position;
            float best = ZoneRadius * ZoneRadius;
            Mode mode = Mode.Ambient;
            foreach (var z in _zones)
            {
                float d = (z.Pos - pos).sqrMagnitude;
                if (d <= best) { best = d; mode = z.Mode; }
            }
            return mode;
        }

        internal static void Clear() => _zones.Clear();

        /// <summary>Vanilla <c>UT_Explosion.Explode</c> with a per-target filter for the classified mode.</summary>
        internal static void Run(UT_Explosion ex, Mode mode)
        {
            Vector3 origin = ex.transform.position;
            CL_CameraControl.ShakeAtPosition(origin, ex.shakeMagnitude, ex.shakeDistance);
            if (mode == Mode.Echo || ex.effects == null) return;

            Collider[] array = Physics.OverlapSphere(origin, ex.maxDistance, ex.hitMask);
            if (array.Length == 0) return;
            var seen = new List<GameEntity>();
            bool prev = ForwardingOwned;
            ForwardingOwned = mode == Mode.Owned;
            try
            {
                for (int i = 0; i < array.Length; i++)
                {
                    var col = array[i];
                    if (col == null) continue;
                    ObjectTagger tagger = col.GetComponent<ObjectTagger>();
                    Hitbox hb = col.GetComponent<Hitbox>();
                    GameEntity ge = hb == null ? col.GetComponent<GameEntity>() : hb.GetGameEntity();
                    if (ge != null)
                    {
                        if (seen.Contains(ge)) continue;
                        seen.Add(ge);
                        if (mode == Mode.Ambient && (ge is RemotePlayerProxy || EntityNet.IsPuppet(ge))) continue;
                    }
                    float dist = Vector3.Distance(origin, col.transform.position);
                    if (tagger == null) continue;
                    foreach (var effect in ex.effects)
                    {
                        if (effect == null || effect.hitTags == null || !tagger.HasTagInList(effect.hitTags.ToArray())) continue;
                        if (dist > effect.distance) break;
                        float k = effect.damageCurve != null ? effect.damageCurve.Evaluate(dist / effect.distance) : 1f;
                        var info = Damageable.DamageInfo.CreateDamageInfo(effect.damage * k * ex.damageMult, ex.damageType, ex.damageTags);
                        info.position = origin;
                        if (ge != null)
                        {
                            ge.Damage(info);
                            float f = effect.forceCurve != null ? effect.forceCurve.Evaluate(dist / effect.distance) : 1f;
                            ge.AddForce((ge.transform.position - origin).normalized * (effect.force * f) + Vector3.up * effect.upwardsForce * f);
                            var rb = col.GetComponent<Rigidbody>();
                            if (rb != null) rb.AddTorque(UnityEngine.Random.insideUnitSphere * effect.torqueMultiplier * (effect.force * f));
                            if (ex.incendiary) ge.AddEffect("fire", ex.incendiaryAmount);
                            if (effect.hitFreeze > 0f && CL_GameManager.gMan != null) CL_GameManager.gMan.FreezeForTime(effect.hitFreeze, 0.01f);
                            break;
                        }
                        col.gameObject.GetComponent<Damageable>()?.Damage(info);
                    }
                }
            }
            finally { ForwardingOwned = prev; }
        }
    }

    /// <summary>Marker put on spawned objects whose explosions have a known origin.</summary>
    public sealed class ExplosionMark : MonoBehaviour { public Explosions.Mode Mode; }

    [HarmonyPatch]
    internal static class ExplosionPatches
    {
        [HarmonyPatch(typeof(UT_Explosion), nameof(UT_Explosion.Explode))]
        [HarmonyPrefix]
        private static bool ExplodePrefix(UT_Explosion __instance)
        {
            if (!Net.Active || __instance == null) return true;
            Explosions.Mode mode;
            try { mode = Explosions.Classify(__instance); }
            catch (Exception e) { CtLog.Debug("[Entities] explosion classify: " + e.Message); return true; }
            switch (mode)
            {
                case Explosions.Mode.Owned: Explosions.OwnedCount++; break;
                case Explosions.Mode.Echo: Explosions.EchoCount++; break;
                default: Explosions.AmbientCount++; break;
            }
            try { Explosions.Run(__instance, mode); }
            catch (Exception e) { CtLog.Warn("[Entities] explosion: " + e.Message); }
            return false;
        }

        /// <summary>Projectile hit effects (the usual explosion source): remember where replicas / origins hit.</summary>
        [HarmonyPatch(typeof(Projectile), "CreateHitEffect")]
        [HarmonyPrefix]
        private static void HitEffectPrefix(Projectile __instance, RaycastHit __0)
        {
            if (!Net.Active) return;
            try { Explosions.RegisterProjectileHit(__instance, __0.point); } catch { }
        }
    }
}
