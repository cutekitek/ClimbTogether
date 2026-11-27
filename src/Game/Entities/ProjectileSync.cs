using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    /// <summary>Marks a projectile that only exists for presentation on this machine (never applies damage).</summary>
    public sealed class ProjectileReplica : MonoBehaviour
    {
        public byte Owner;
        public uint Seq;
    }

    /// <summary>Marks a projectile this machine fired and broadcast.</summary>
    public sealed class ProjectileOrigin : MonoBehaviour
    {
        public uint Seq;
    }

    /// <summary>
    /// Projectiles. <c>Projectile.Initialize</c> is the choke point: the shooter's machine (the local player's weapon,
    /// or the authority of the shooting denizen) broadcasts <see cref="ProjectileMsg"/>; every other peer instantiates
    /// the same prefab, marks it <see cref="ProjectileReplica"/> and lets it fly (ballistics are deterministic given
    /// origin + velocity). Replicas skip <c>OnDamage</c>; the shooter's copy is the one whose hits count (entity hits
    /// become DamageRequests when the shooter is a client; player hits go through the proxy forwarding of WS-D).
    /// Velocity-multiplier changes (charged/held shots) and homing targets are sent as updates.
    /// </summary>
    public static class ProjectileSync
    {
        private static readonly AccessTools.FieldRef<Projectile, GameEntity> SourceEntity = AccessTools.FieldRefAccess<Projectile, GameEntity>("sourceEntity");
        private static readonly AccessTools.FieldRef<Projectile, float> VelMult = AccessTools.FieldRefAccess<Projectile, float>("velMult");
        private static readonly AccessTools.FieldRef<Projectile, Vector3> Velocity = AccessTools.FieldRefAccess<Projectile, Vector3>("velocity");

        private static uint _seq;
        private static readonly Dictionary<ulong, Projectile> _replicas = new Dictionary<ulong, Projectile>();
        private static readonly Dictionary<string, Projectile> _prefabs = new Dictionary<string, Projectile>();
        private static float _nextPrefabScan;
        public static int Sent, Received, Unknown, ReplicaHitsSkipped;

        private static ulong Key(byte owner, uint seq) => ((ulong)owner << 32) | seq;

        public static string PrefabName(GameObject go)
        {
            string n = go.name;
            int i = n.IndexOf("(Clone)", StringComparison.Ordinal);
            return (i >= 0 ? n.Substring(0, i) : n).Trim();
        }

        /// <summary>Postfix of Projectile.Initialize on the shooter.</summary>
        internal static void OnInitialized(Projectile p)
        {
            if (!Net.Active || Net.Suppressed || p == null || p.GetComponent<ProjectileReplica>() != null) return;
            var src = SourceEntity(p);
            byte srcPeer = NetConst.InvalidPeer;
            NetId srcId = NetId.None;
            var lp = ENT_Player.GetPlayer();
            if (src != null && lp != null && src == (GameEntity)lp) srcPeer = Net.LocalPeer;
            else
            {
                var net = EntityNet.Of(src);
                if (net == null || !net.IsRegistered) return;          // world traps etc. run locally everywhere
                if (!net.HasAuthority) { p.gameObject.AddComponent<ProjectileReplica>(); return; } // should not happen
                srcId = net.Id;
            }

            var origin = p.GetComponent<ProjectileOrigin>();
            if (origin == null) { origin = p.gameObject.AddComponent<ProjectileOrigin>(); origin.Seq = ++_seq; }

            var t = p.transform;
            ushort lvl = LevelSpace.ToLocal(t.position, out var local);
            Vector3 vel = Velocity(p);
            if (lvl != LevelSpace.NoLevel && LevelSpace.TryGetLevel(lvl, out var lt)) vel = lt.InverseTransformDirection(vel);
            var m = new ProjectileMsg
            {
                Kind = ProjectileMsg.KindInit, Seq = origin.Seq, Prefab = PrefabName(p.gameObject),
                Level = lvl, LocalPos = local, LocalRot = LevelSpace.RotToLocal(lvl, t.rotation),
                LocalVelocity = vel, VelMult = VelMult(p), Source = srcId, SourcePeer = srcPeer,
            };
            Net.Send(m, Target.Others, Delivery.Reliable);
            Sent++;
            if (ProjectileSteering.IsSteered(p) && p.GetComponent<ProjectilePoseStreamer>() == null)
                p.gameObject.AddComponent<ProjectilePoseStreamer>().Seq = origin.Seq;
        }

        internal static void OnVelMult(Projectile p)
        {
            if (!Net.Active || Net.Suppressed || p == null) return;
            var origin = p.GetComponent<ProjectileOrigin>();
            if (origin == null) return;
            ushort lvl = LevelSpace.ToLocal(p.transform.position, out var local);
            Net.Send(new ProjectileMsg { Kind = ProjectileMsg.KindVelMult, Seq = origin.Seq, VelMult = VelMult(p), Level = lvl, LocalPos = local },
                Target.Others, Delivery.Reliable);
        }

        internal static void OnTarget(Projectile p, Transform target)
        {
            if (!Net.Active || Net.Suppressed || p == null) return;
            var origin = p.GetComponent<ProjectileOrigin>();
            if (origin == null) return;
            var m = new ProjectileMsg { Kind = ProjectileMsg.KindTarget, Seq = origin.Seq, TargetPeer = NetConst.InvalidPeer };
            var pl = AIPlayer.ForTransform(target);
            if (pl != null) m.TargetPeer = pl.Peer;
            else if (target != null)
            {
                var ge = target.GetComponentInParent<GameEntity>();
                var net = EntityNet.Of(ge);
                if (net != null && net.IsRegistered) m.TargetEntity = net.Id;
            }
            Net.Send(m, Target.Others, Delivery.Reliable);
        }

        internal static void OnMessage(ProjectileMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal) return;
            ulong key = Key(ctx.Sender, m.Seq);
            if (m.Kind != ProjectileMsg.KindInit)
            {
                if (!_replicas.TryGetValue(key, out var rp) || rp == null) return;
                using (Net.Suppress())
                {
                    if (m.Kind == ProjectileMsg.KindVelMult)
                    {
                        if (LevelSpace.TryToWorld(m.Level, m.LocalPos, out var wp)) rp.transform.position = wp;
                        rp.SetVelocityMultiplier(m.VelMult);
                    }
                    else
                    {
                        Transform tgt = null;
                        if (m.TargetPeer != NetConst.InvalidPeer) tgt = PlayerRegistry.Get(m.TargetPeer)?.TargetObject?.transform;
                        else if (Replicator.TryGet(m.TargetEntity, out var o)) tgt = o.transform;
                        if (tgt != null) rp.SetTarget(tgt);
                    }
                }
                return;
            }

            Received++;
            var prefab = FindPrefab(m.Prefab);
            if (prefab == null) { Unknown++; CtLog.Debug("[Entities] unknown projectile prefab " + m.Prefab); return; }
            if (!LevelSpace.TryToWorld(m.Level, m.LocalPos, out var pos)) return;
            var rot = LevelSpace.RotToWorld(m.Level, m.LocalRot);
            Vector3 vel = m.LocalVelocity;
            if (m.Level != LevelSpace.NoLevel && LevelSpace.TryGetLevel(m.Level, out var lt)) vel = lt.TransformDirection(vel);

            GameEntity source = null;
            if (m.SourcePeer != NetConst.InvalidPeer) source = PlayerRegistry.Get(m.SourcePeer)?.Entity;
            else if (Replicator.TryGet(m.Source, out var so) && so is EntityNet en) source = en.Entity;

            try
            {
                _replicas.TryGetValue(key, out var existing);
                Projectile p = existing;
                using (Net.Suppress())
                {
                    if (p == null)
                    {
                        p = UnityEngine.Object.Instantiate(prefab, pos, rot);
                        var rep = p.gameObject.AddComponent<ProjectileReplica>();
                        rep.Owner = ctx.Sender; rep.Seq = m.Seq;
                        // steered kinds (boomerang scissors, return rebar, homing) follow the shooter's pose stream
                        // instead of running their own steering against THIS machine's player
                        if (ProjectileSteering.IsSteered(p)) p.gameObject.AddComponent<ProjectileReplicaDriver>();
                        _replicas[key] = p;
                    }
                    else p.transform.SetPositionAndRotation(pos, rot);
                    float speed = Mathf.Abs(p.speed) > 1e-4f ? p.speed : 1f;
                    p.Initialize(vel / speed, source, null);
                    if (source != null) p.AddIgnore(source.gameObject);
                    if (!Mathf.Approximately(m.VelMult, 1f)) p.SetVelocityMultiplier(m.VelMult);
                }
            }
            catch (Exception e) { CtLog.Debug("[Entities] projectile replica: " + e.Message); }

            if (_replicas.Count > 256) Gc();
        }

        /// <summary>Pose stream of a steered projectile (shooter → replicas).</summary>
        internal static void OnPose(ProjectilePoseMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal) return;
            if (!_replicas.TryGetValue(Key(ctx.Sender, m.Seq), out var p) || p == null) return;
            var d = p.GetComponent<ProjectileReplicaDriver>();
            if (d != null) d.Push(m);
        }

        /// <summary>The shooter's steered projectile is gone: remove the replica.</summary>
        internal static void OnEnd(ProjectileEndMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal) return;
            ulong key = Key(ctx.Sender, m.Seq);
            if (!_replicas.TryGetValue(key, out var p)) return;
            _replicas.Remove(key);
            if (p != null) { ProjectileSteering.ReplicasEnded++; UnityEngine.Object.Destroy(p.gameObject); }
        }

        private static void Gc()
        {
            var dead = new List<ulong>();
            foreach (var kv in _replicas) if (kv.Value == null) dead.Add(kv.Key);
            foreach (var k in dead) _replicas.Remove(k);
        }

        public static int ReplicaCount { get { int n = 0; foreach (var v in _replicas.Values) if (v != null) n++; return n; } }

        private static Projectile FindPrefab(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            if (_prefabs.TryGetValue(name, out var p) && p != null) return p;
            if (Time.realtimeSinceStartup < _nextPrefabScan) return null;
            _nextPrefabScan = Time.realtimeSinceStartup + 3f;
            foreach (var pr in Resources.FindObjectsOfTypeAll<Projectile>())
            {
                if (pr == null || pr.gameObject.scene.IsValid()) continue; // assets only
                _prefabs[pr.gameObject.name] = pr;
            }
            return _prefabs.TryGetValue(name, out p) ? p : null;
        }

        internal static void Clear() { _replicas.Clear(); _seq = 0; }
    }

    [HarmonyPatch]
    internal static class ProjectilePatches
    {
        [HarmonyPatch(typeof(Projectile), nameof(Projectile.Initialize))]
        [HarmonyPostfix]
        private static void InitPostfix(Projectile __instance)
        {
            try { ProjectileSync.OnInitialized(__instance); }
            catch (Exception e) { CtLog.Debug("[Entities] projectile init: " + e.Message); }
        }

        [HarmonyPatch(typeof(Projectile), nameof(Projectile.SetVelocityMultiplier))]
        [HarmonyPostfix]
        private static void VelMultPostfix(Projectile __instance) => ProjectileSync.OnVelMult(__instance);

        [HarmonyPatch(typeof(Projectile), nameof(Projectile.SetTarget))]
        [HarmonyPostfix]
        private static void TargetPostfix(Projectile __instance, Transform __0) => ProjectileSync.OnTarget(__instance, __0);

        private static readonly AccessTools.FieldRef<Projectile, List<Transform>> HasHitList =
            AccessTools.FieldRefAccess<Projectile, List<Transform>>("hasHit");

        /// <summary>
        /// Replicas (presentation copies of another peer's projectile) skip HitInteractions entirely: no forces on
        /// local objects, no knock-off of the local player (the shooter's copy forwards it through the proxy), no
        /// button presses / skewering on this machine. Only the hit tagger swap (entity tagger for hitboxes, which
        /// picks the custom hit effect) and the hit sound are kept.
        ///
        /// Shooter's copy: HitInteractions treats anything tagged "Player" as ENT_Player for knock-off/grip damage; a
        /// remote player's proxy has the tag but no ENT_Player, which would throw. Those two effects are disabled for
        /// that one hit and forwarded to the owner instead (<see cref="GripHitMsg"/>).
        /// </summary>
        [HarmonyPatch(typeof(Projectile), "HitInteractions")]
        [HarmonyPrefix]
        private static bool HitPrefix(Projectile __instance, ref RaycastHit __0, ref ObjectTagger __1, ref bool __2, ref bool __3,
            out (bool knock, float stamina, bool touched) __state)
        {
            __state = default;
            if (!Net.Active) return true;
            var col = __0.collider;
            if (__instance != null && __instance.GetComponent<ProjectileReplica>() != null)
            {
                __3 = false;
                try { ReplicaHit(__instance, col, ref __1); } catch (Exception e) { CtLog.Debug("[Entities] replica hit: " + e.Message); }
                ProjectileSync.ReplicaHitsSkipped++;
                return false;
            }
            if (col == null) return true;
            GameEntity ge = col.GetComponent<GameEntity>();
            if (ge == null && col.TryGetComponent<Hitbox>(out var hb)) ge = hb.GetGameEntity();
            if (ge == null || ge is ENT_Player || ge.GetComponent<ENT_Player>() != null) return true;
            var tagger = ge.GetTagger();
            if (tagger == null || !tagger.HasTag("Player")) return true;
            __state = (__instance.knockHold, __instance.staminaDamage, true);
            var proxy = GripForward.Proxy(ge);
            if (proxy != null && (tagger.HasTag("Entity") || tagger.HasTag("Prop")) && (__instance.knockHold || __instance.staminaDamage > 0f))
            {
                var hits = HasHitList(__instance);
                if (hits == null || !hits.Contains(ge.transform))
                {
                    var m = new GripHitMsg { Cooldown = 0.1f, Threshold = -1f, Stamina = __instance.staminaDamage > 0f ? __instance.staminaDamage : 0f };
                    if (__instance.knockHold) m.Flags = GripHitMsg.FlagDrop | GripHitMsg.FlagCanResist;
                    GripForward.Send(proxy, m);
                }
            }
            __instance.knockHold = false;
            __instance.staminaDamage = 0f;
            return true;
        }

        private static void ReplicaHit(Projectile p, Collider col, ref ObjectTagger tagger)
        {
            if (col == null || tagger == null) return;
            var original = tagger;
            if (tagger.HasTag("Hitbox") && col.TryGetComponent<Hitbox>(out var hb))
            {
                var ge = hb.GetGameEntity();
                if (ge != null && ge.GetTagger() != null) tagger = ge.GetTagger();
            }
            if (col.GetComponent<Damageable>() != null && !original.HasTag("NoHitSound"))
                p.PlaySound(original.HasTag("WeakSpot") ? "hitWeakSpotSound" : "hitDamageSound");
        }

        [HarmonyPatch(typeof(Projectile), "HitInteractions")]
        [HarmonyFinalizer]
        private static void HitFinalizer(Projectile __instance, (bool knock, float stamina, bool touched) __state)
        {
            if (!__state.touched || __instance == null) return;
            __instance.knockHold = __state.knock;
            __instance.staminaDamage = __state.stamina;
        }
    }
    /// <summary>Replicas are presentation only: Projectile.OnDamage (and every subclass override) applies nothing.</summary>
    [HarmonyPatch]
    internal static class ProjectileReplicaDamagePatch
    {
        private static IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            foreach (var t in EntityFamilies.GameTypes())
            {
                if (!typeof(Projectile).IsAssignableFrom(t)) continue;
                var m = AccessTools.DeclaredMethod(t, "OnDamage");
                if (m != null && !m.IsAbstract) yield return m;
            }
        }

        private static bool Prefix(Projectile __instance, ref bool __result)
        {
            if (__instance == null || __instance.GetComponent<ProjectileReplica>() == null) return true;
            __result = false;
            return false;
        }
    }
}