using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    public sealed class ProjectileReplica : MonoBehaviour
    {
        public byte Owner;
        public uint Seq;
    }

    public sealed class ProjectileOrigin : MonoBehaviour
    {
        public uint Seq;
    }

    public static class ProjectileSync
    {
        private static readonly AccessTools.FieldRef<Projectile, float> VelMult = AccessTools.FieldRefAccess<Projectile, float>("velMult");

        private static uint _seq;
        private static readonly Dictionary<ulong, Projectile> _replicas = new Dictionary<ulong, Projectile>();
        private static readonly Dictionary<uint, Projectile> _local = new Dictionary<uint, Projectile>();
        private static readonly Dictionary<string, Projectile> _prefabs = new Dictionary<string, Projectile>();
        private static float _nextPrefabScan;
        public static int Sent, Received, Unknown, ReplicaHitsSkipped;

        private static ulong Key(byte owner, uint seq) => ((ulong)owner << 32) | seq;

        public static string PrefabName(GameObject go)
        {
            return ClimbTogether.PrefabName.Of(go.name);
        }

        internal static void OnInitialized(Projectile p)
        {
            if (!Net.Active || Net.Suppressed || p == null || p.GetComponent<ProjectileReplica>() != null) return;
            var src = GameFields.ProjectileSource(p);
            byte srcPeer = NetConst.InvalidPeer;
            NetId srcId = NetId.None;
            var lp = ENT_Player.GetPlayer();
            if (src != null && lp != null && src == (GameEntity)lp) srcPeer = Net.LocalPeer;
            else
            {
                var net = EntityNet.Of(src);
                if (net == null || !net.IsRegistered) return;
                if (!net.HasAuthority) { p.gameObject.AddComponent<ProjectileReplica>(); return; }
                srcId = net.Id;
            }

            var origin = p.GetComponent<ProjectileOrigin>();
            if (origin == null) { origin = p.gameObject.AddComponent<ProjectileOrigin>(); origin.Seq = ++_seq; }

            SendInit(p, origin.Seq, srcId, srcPeer, NetConst.InvalidPeer);
            if (ProjectileSteering.IsSteered(p) && p.GetComponent<ProjectilePoseStreamer>() == null)
            {
                p.gameObject.AddComponent<ProjectilePoseStreamer>().Seq = origin.Seq;
                _local[origin.Seq] = p;
                if (_local.Count > 256) Gc();
            }
        }

        private static void SendInit(Projectile p, uint seq, NetId source, byte sourcePeer, byte hitPeer)
        {
            var t = p.transform;
            ushort lvl = LevelSpace.ToLocal(t.position, out var local);
            Vector3 vel = GameFields.ProjectileVelocity(p);
            if (lvl != LevelSpace.NoLevel && LevelSpace.TryGetLevel(lvl, out var lt)) vel = lt.InverseTransformDirection(vel);
            Net.Send(new ProjectileMsg
            {
                Kind = ProjectileMsg.KindInit, Seq = seq, Prefab = PrefabName(p.gameObject),
                Level = lvl, LocalPos = local, LocalRot = LevelSpace.RotToLocal(lvl, t.rotation),
                LocalVelocity = vel, VelMult = VelMult(p), Source = source, SourcePeer = sourcePeer, TargetPeer = hitPeer,
            }, Target.Others, Delivery.Reliable);
            Sent++;
        }

        internal static void OnBounced(Projectile p, byte hitPeer)
        {
            if (!Net.Active || Net.Suppressed || p == null || ProjectileSteering.IsSteered(p)) return;
            var origin = p.GetComponent<ProjectileOrigin>();
            if (origin != null) SendInit(p, origin.Seq, NetId.None, Net.LocalPeer, hitPeer);
        }

        private static readonly System.Reflection.MethodInfo CreateHitEffect = AccessTools.Method(typeof(Projectile), "CreateHitEffect");

        internal static void OnPlayerImpact(Projectile p, RaycastHit hit)
        {
            if (Net.Suppressed || p == null) return;
            var origin = p.GetComponent<ProjectileOrigin>();
            if (origin == null) return;
            ushort lvl = LevelSpace.ToLocal(hit.point, out var local);
            Net.Send(new ProjectileMsg { Kind = ProjectileMsg.KindImpact, Seq = origin.Seq, Level = lvl, LocalPos = local, LocalRot = LevelSpace.RotToLocal(lvl, Quaternion.LookRotation(hit.normal)) },
                Target.Others, Delivery.Reliable);
        }

        private static void ReplicaImpact(Projectile p, ProjectileMsg m)
        {
            if (p.HasHitSurface() || !LevelSpace.TryToWorld(m.Level, m.LocalPos, out var at)) return;
            p.transform.position = at;
            var hit = new RaycastHit { point = at, normal = LevelSpace.RotToWorld(m.Level, m.LocalRot) * Vector3.forward };
            CreateHitEffect.Invoke(p, new object[] { hit, new Projectile.HitEffect { hitEffect = p.hitEffect, hitType = Projectile.HitType.none } });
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
            if (!Players.Finite.Ok(m.VelMult) || !Players.Finite.Ok(m.LocalPos)) return;
            if (m.Kind == ProjectileMsg.KindInit && (!Players.Finite.Ok(m.LocalVelocity) || m.LocalVelocity.sqrMagnitude > 1e8f
                || !Players.Finite.Ok(m.LocalRot.x) || !Players.Finite.Ok(m.LocalRot.y) || !Players.Finite.Ok(m.LocalRot.z) || !Players.Finite.Ok(m.LocalRot.w))) return;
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
                    else if (m.Kind == ProjectileMsg.KindImpact) ReplicaImpact(rp, m);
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
                bool bounced = m.TargetPeer != NetConst.InvalidPeer;
                using (Net.Suppress())
                {
                    if (bounced && p != null && p.HasHitSurface()) { UnityEngine.Object.Destroy(p.gameObject); p = null; }
                    if (p == null)
                    {
                        p = UnityEngine.Object.Instantiate(prefab, pos, rot);
                        var rep = p.gameObject.AddComponent<ProjectileReplica>();
                        rep.Owner = ctx.Sender; rep.Seq = m.Seq;
                        if (ProjectileSteering.IsSteered(p)) p.gameObject.AddComponent<ProjectileReplicaDriver>();
                        if (p is Projectile_Grapple g && m.SourcePeer != NetConst.InvalidPeer) GrappleTether.Attach(g, m.SourcePeer);
                        _replicas[key] = p;
                    }
                    else p.transform.SetPositionAndRotation(pos, rot);
                    float speed = Mathf.Abs(p.speed) > 1e-4f ? p.speed : 1f;
                    p.Initialize(vel / speed, source, null);
                    if (source != null) p.AddIgnore(source.gameObject);
                    if (Players.PlayerGrab.Bodies.TryGetValue(m.SourcePeer, out var body) && body != null) p.AddIgnore(body.gameObject);
                    if (bounced)
                    {
                        p.lastPos = pos;
                        ProjectilePlayerHits.IgnorePlayer(p, m.TargetPeer);
                        ProjectilePlayerHits.ReplicaBounces++;
                    }
                    GrappleTether.KeepAlive(p);
                    if (!Mathf.Approximately(m.VelMult, 1f)) p.SetVelocityMultiplier(m.VelMult);
                }
            }
            catch (Exception e) { CtLog.Debug("[Entities] projectile replica: " + e.Message); }

            if (_replicas.Count > 256) Gc();
        }

        internal static void OnPose(ProjectilePoseMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal) return;
            if (!_replicas.TryGetValue(Key(ctx.Sender, m.Seq), out var p) || p == null) return;
            var d = p.GetComponent<ProjectileReplicaDriver>();
            if (d != null) d.Push(m);
            if (p is Projectile_ReturnRebar rr && rr.hitRootObject != null && rr.hitRootObject.activeSelf != m.Stuck)
            {
                if (m.Stuck && LevelSpace.TryToWorld(m.Level, m.LocalPos, out var at)) rr.transform.SetPositionAndRotation(at, LevelSpace.RotToWorld(m.Level, m.LocalRot));
                rr.hitRootObject.SetActive(m.Stuck);
                if (m.Stuck && rr.hitSound != null && rr.hitSound.Count > 0) AudioManager.PlaySound(rr.hitSound[UnityEngine.Random.Range(0, rr.hitSound.Count)], rr.transform.position);
                CtLog.Debug($"[Entities] rebar #{m.Seq} from peer {ctx.Sender}: {(m.Stuck ? "stuck" : "freed")}");
            }
            var gt = p.GetComponent<GrappleTether>();
            if (gt != null && gt.Tethered != m.Tethered)
            {
                gt.Tethered = m.Tethered;
                CtLog.Debug($"[Entities] grapple piton #{m.Seq} from peer {ctx.Sender}: tether {(m.Tethered ? "attached" : "released")}");
            }
        }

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
            var deadLocal = new List<uint>();
            foreach (var kv in _local) if (kv.Value == null) deadLocal.Add(kv.Key);
            foreach (var k in deadLocal) _local.Remove(k);
        }

        public static Projectile Find(byte owner, uint seq)
        {
            if (seq == 0) return null;
            Projectile p;
            if (owner == Net.LocalPeer) _local.TryGetValue(seq, out p);
            else _replicas.TryGetValue(Key(owner, seq), out p);
            return p != null ? p : null;
        }

        public static int ReplicaCount { get { int n = 0; foreach (var v in _replicas.Values) if (v != null) n++; return n; } }

        internal static Projectile FindPrefab(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            if (_prefabs.TryGetValue(name, out var p) && p != null) return p;
            if (Time.realtimeSinceStartup < _nextPrefabScan) return null;
            _nextPrefabScan = Time.realtimeSinceStartup + 3f;
            foreach (var pr in Resources.FindObjectsOfTypeAll<Projectile>())
            {
                if (pr == null || pr.gameObject.scene.IsValid()) continue;
                bool nested = pr.transform.parent != null;
                if (nested && _prefabs.TryGetValue(pr.gameObject.name, out var known) && known != null) continue;
                _prefabs[pr.gameObject.name] = pr;
            }
            return _prefabs.TryGetValue(name, out p) ? p : null;
        }

        internal static void Clear() { _replicas.Clear(); _local.Clear(); _seq = 0; }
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

        internal struct HitState { public bool Touched, Knock, Impact; public float Stamina; public Vector3 Velocity; }

        [HarmonyPatch(typeof(Projectile), "HitInteractions")]
        [HarmonyPrefix]
        private static bool HitPrefix(Projectile __instance, ref RaycastHit __0, ref ObjectTagger __1, ref bool __2, ref bool __3,
            out HitState __state)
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
            __state = new HitState { Touched = true, Knock = __instance.knockHold, Stamina = __instance.staminaDamage, Velocity = GameFields.ProjectileVelocity(__instance) };
            if (ProjectilePlayerHits.TakeImpact(__instance, out var impact)) { __state.Impact = true; GameFields.ProjectileVelocity(__instance) = impact; }
            var proxy = GripForward.Proxy(ge);
            var lp = ENT_Player.GetPlayer();
            bool own = lp != null && GameFields.ProjectileSource(__instance) == (GameEntity)lp;
            if (proxy != null && (!own || Players.Pvp.On) && (tagger.HasTag("Entity") || tagger.HasTag("Prop")) && (__instance.knockHold || __instance.staminaDamage > 0f))
            {
                var hits = HasHitList(__instance);
                if (hits == null || !hits.Contains(ge.transform))
                {
                    var m = new GripHitMsg { Cooldown = 0.1f, Threshold = -1f, Stamina = __instance.staminaDamage > 0f ? __instance.staminaDamage : 0f };
                    if (__instance.knockHold) m.Flags = GripHitMsg.FlagDrop | GripHitMsg.FlagCanResist;
                    GripForward.Send(proxy, m, own);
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
        private static void HitFinalizer(Projectile __instance, HitState __state)
        {
            if (!__state.Touched || __instance == null) return;
            __instance.knockHold = __state.Knock;
            __instance.staminaDamage = __state.Stamina;
            if (__state.Impact) GameFields.ProjectileVelocity(__instance) = __state.Velocity;
        }
    }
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