using System;
using System.Collections.Generic;
using ClimbTogether.Game.Players;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    public static class Explosions
    {
        public enum Mode : byte { Ambient = 0, Owned = 1, Echo = 2 }

        private struct Zone { public Vector3 Pos; public float Time; public Mode Mode; public byte Attacker; }
        private static readonly List<Zone> _zones = new List<Zone>();
        private const float ZoneRadius = 1.5f, ZoneLifetime = 1.5f;

        public static int OwnedCount, EchoCount, AmbientCount;

        [ThreadStatic] internal static bool ForwardingOwned;
        internal static byte Attacker = NetConst.InvalidPeer;

        internal static void RegisterProjectileHit(Projectile p, Vector3 pos)
        {
            if (!Net.Active || p == null) return;
            Mode m;
            if (p.GetComponent<ProjectileReplica>() != null) m = Mode.Echo;
            else if (p.GetComponent<ProjectileOrigin>() != null) m = Mode.Owned;
            else return;
            Prune();
            _zones.Add(new Zone { Pos = pos, Time = Time.time, Mode = m, Attacker = m == Mode.Owned ? AttackerOf(p) : NetConst.InvalidPeer });
        }

        private static byte AttackerOf(Projectile p) => GameFields.ProjectileSource(p) is ENT_Player ? Net.LocalPeer : NetConst.InvalidPeer;

        internal static void MarkSpawned(GameObject go, Mode m, byte attacker = NetConst.InvalidPeer)
        {
            if (go == null) return;
            var mk = go.GetComponent<ExplosionMark>() ?? go.AddComponent<ExplosionMark>();
            mk.Mode = m;
            mk.Attacker = attacker;
        }

        private static void Prune()
        {
            float now = Time.time;
            _zones.RemoveAll(z => now - z.Time > ZoneLifetime || now < z.Time);
        }

        public static Mode Classify(UT_Explosion ex, out byte attacker)
        {
            attacker = NetConst.InvalidPeer;
            if (ex == null) return Mode.Ambient;
            var mk = ex.GetComponentInParent<ExplosionMark>();
            if (mk != null) { attacker = mk.Attacker; return mk.Mode; }
            if (ex.GetComponentInParent<ProjectileReplica>() != null) return Mode.Echo;
            var origin = ex.GetComponentInParent<ProjectileOrigin>();
            if (origin != null) { attacker = AttackerOf(origin.GetComponent<Projectile>()); return Mode.Owned; }
            Prune();
            Vector3 pos = ex.transform.position;
            float best = ZoneRadius * ZoneRadius;
            Mode mode = Mode.Ambient;
            foreach (var z in _zones)
            {
                float d = (z.Pos - pos).sqrMagnitude;
                if (d <= best) { best = d; mode = z.Mode; attacker = z.Attacker; }
            }
            return mode;
        }

        internal static void Clear() => _zones.Clear();

        internal static void Run(UT_Explosion ex, Mode mode, byte attacker)
        {
            Vector3 origin = ex.transform.position;
            CL_CameraControl.ShakeAtPosition(origin, ex.shakeMagnitude, ex.shakeDistance);
            if (mode == Mode.Echo || ex.effects == null) return;

            Collider[] array = Physics.OverlapSphere(origin, ex.maxDistance, ex.hitMask);
            if (array.Length == 0) return;
            var seen = new List<GameEntity>();
            bool prev = ForwardingOwned;
            byte prevAttacker = Attacker;
            Attacker = attacker;
            bool otherPlayer = attacker != NetConst.InvalidPeer && attacker != Net.LocalPeer;
            ForwardingOwned = mode == Mode.Owned;
            try
            {
                for (int i = 0; i < array.Length; i++)
                {
                    var col = array[i];
                    if (col == null || ProjectilePlayerHits.IsGrabBody(col)) continue;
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
                    bool victim = otherPlayer && ge is ENT_Player, harmless = victim && !Pvp.On;
                    foreach (var effect in ex.effects)
                    {
                        if (effect == null || effect.hitTags == null || !tagger.HasTagInList(effect.hitTags.ToArray())) continue;
                        if (dist > effect.distance) break;
                        float k = effect.damageCurve != null ? effect.damageCurve.Evaluate(dist / effect.distance) : 1f;
                        var info = Damageable.DamageInfo.CreateDamageInfo(effect.damage * k * ex.damageMult, ex.damageType, ex.damageTags);
                        info.position = origin;
                        if (victim) info.sourceEntity = PlayerRegistry.Get(attacker)?.Entity;
                        if (ge != null)
                        {
                            if (victim) Pvp.Exploded(attacker, info.amount, harmless);
                            if (harmless) break;
                            ge.Damage(info);
                            float f = effect.forceCurve != null ? effect.forceCurve.Evaluate(dist / effect.distance) : 1f;
                            if (victim) f *= Pvp.Knockback;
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
            finally { ForwardingOwned = prev; Attacker = prevAttacker; }
        }
    }

    public sealed class ExplosionMark : MonoBehaviour { public Explosions.Mode Mode; public byte Attacker = NetConst.InvalidPeer; }

    [HarmonyPatch]
    internal static class ExplosionPatches
    {
        [HarmonyPatch(typeof(UT_Explosion), nameof(UT_Explosion.Explode))]
        [HarmonyPrefix]
        private static bool ExplodePrefix(UT_Explosion __instance)
        {
            if (!Net.Active || __instance == null) return true;
            Explosions.Mode mode;
            byte attacker;
            try { mode = Explosions.Classify(__instance, out attacker); }
            catch (Exception e) { CtLog.Debug("[Entities] explosion classify: " + e.Message); return true; }
            switch (mode)
            {
                case Explosions.Mode.Owned: Explosions.OwnedCount++; break;
                case Explosions.Mode.Echo: Explosions.EchoCount++; break;
                default: Explosions.AmbientCount++; break;
            }
            try { Explosions.Run(__instance, mode, attacker); }
            catch (Exception e) { CtLog.Warn("[Entities] explosion: " + e.Message); }
            return false;
        }

        [HarmonyPatch(typeof(Projectile), "CreateHitEffect")]
        [HarmonyPrefix]
        private static void HitEffectPrefix(Projectile __instance, RaycastHit __0)
        {
            if (!Net.Active) return;
            try { Explosions.RegisterProjectileHit(__instance, __0.point); } catch { }
        }

        [HarmonyPatch(typeof(Projectile), "CreateHitEffect")]
        [HarmonyPostfix]
        private static void HitEffectPostfix(Projectile __instance, RaycastHit __0)
        {
            if (Net.Active && ProjectilePlayerHits.IsGrabBody(__0.collider)) ProjectileSync.OnPlayerImpact(__instance, __0);
        }
    }
}
