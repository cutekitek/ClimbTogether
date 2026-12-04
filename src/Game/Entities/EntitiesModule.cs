using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    /// <summary>
    /// Entities, AI, projectiles, death mass. Wires messages, the Entity spawn kind, the GameEntity SpawnRouting
    /// handler (order 50), the "entities" JoinSync provider (order 50) and static-entity registration on
    /// StaticIds.LevelIndexed.
    /// </summary>
    public sealed class EntitiesModule : CtModule
    {
        public override string Name => "Entities";
        public override int Order => 20;

        private CL_GameManager _hookedGMan;
        private float _nextGc;

        public override void Init()
        {
            Net.On<EntityKilledMsg>(EntityKills.OnKilledMsg);
            Net.On<DamageRequestMsg>(EntityKills.OnDamageRequest);
            Net.On<EntityAttackMsg>(OnAttack);
            Net.On<EntityHurtMsg>(OnHurt);
            Net.On<TurretShotMsg>(OnTurretShot);
            Net.On<ProjectileMsg>(ProjectileSync.OnMessage);
            Net.On<MassReportMsg>(MassControl.OnReport);
            Net.On<MassEffectMsg>(MassControl.OnEffectMsg);
            Net.On<MassChaseMsg>(MassAbyss.OnChaseMsg);   // Abyss nearest-player chase: host announces the target
            Net.On<MassCommandMsg>(MassGate.OnCommand);
            MassLevels.Init();
            Net.On<TickAttachMsg>(OnTickAttach);
            Net.On<GripHitMsg>(GripForward.OnMessage);
            Net.On<EggSackMsg>(EggSacks.OnMessage);
            Net.On<TongueHitMsg>(BarnacleSync.OnTongueHitMsg);
            Net.On<TongueReleaseMsg>(BarnacleSync.OnReleaseMsg);
            Net.On<ProjectilePoseMsg>(ProjectileSync.OnPose);
            Net.On<ProjectileEndMsg>(ProjectileSync.OnEnd);
            Net.On<TurretCarryMsg>(EntityNet.OnCarryMsg);
            Net.On<VentVictimMsg>(VentBrain.OnVictimMsg);
            Net.On<VentReleaseMsg>(VentBrain.OnReleaseMsg);
            Net.On<GantryBatteryMsg>(EntityPickups.OnBatteryMsg);
            Net.On<EntityTakenMsg>(EntityPickups.OnTakenMsg);
            RoachSync.Init();   // explosive roaches, roaches on the bazaar counter (EntitiesBase + 42..43)
            MotherSync.Init();  // the Nest mother's anger is shared (EntitiesBase + 44)
            RoachCounter.Init(); // dropped denizen items get their drop layer everywhere (EntitiesBase + 45)

            NetSpawner.RegisterKind(SpawnKinds.Entity, EntitySpawns.Factory);
            SpawnRouting.Register(50, EntitySpawns.Route);
            JoinSync.Register("entities", 50, JoinStash.Write, JoinStash.Read);

            StaticIds.LevelIndexed += EntitySpawns.OnLevelIndexed;
            StaticIds.LevelForgotten += EntitySpawns.OnLevelForgotten;
        }

        public override void Update()
        {
            AIPlayer.Tick(Time.deltaTime);
            HookEntityStart();
            MassNet.Ensure();
            if (Net.IsHost) MassControl.HostUpdate();
            BarnacleSync.Tick();
            ProxyContact.Tick();
            EncounterZones.Tick();
            RoachCounter.Tick();
            EntityKills.TickDeferred();
            SpawnCapture.Flush();
            if (Time.unscaledTime > _nextGc)
            {
                _nextGc = Time.unscaledTime + 10f;
                EntityNet.Gc();
                Targeting.Gc();
            }
        }

        public override void LateUpdate()
        {
            SpawnCapture.Flush();
            if (Net.IsClient) MassControl.ClientLateUpdate();
        }

        public override void OnSceneLoaded(string sceneName)
        {
            SpawnCapture.Clear();
            ProjectileSync.Clear();
            Targeting.Clear();
            Explosions.Clear();
            RoachSync.Clear();
            MotherSync.Clear();
            RoachCounter.Clear();
            EncounterZones.Clear();
            MassRun.OnSceneLoaded(sceneName);   // a new run starts with a clean mass state (MassRun.cs)
        }

        public override void OnSessionStarted()
        {
            EntityKills.Clear();
            MassControl.Clear();
            AIPlayer.Clear();
            // statics indexed before the session started (unlikely) get registered lazily
            EntitySpawns.RegisterExistingStatics();
        }

        public override void OnSessionEnded(string reason)
        {
            EntityKills.Clear();
            MassControl.Clear();
            ProjectileSync.Clear();
            SpawnCapture.Clear();
            JoinStash.Clear();
            AIPlayer.Clear();
        }

        public override void OnPeerLeft(NetPeerInfo peer)
        {
            MassControl.ForgetPeer(peer.Id);
            // ticks attached to the leaving player: the replicator returns authority to the host
        }

        /// <summary>
        /// Every replicated-family entity gets an EntityNet as soon as it starts (non-Harmony hook
        /// CL_GameManager.gameEntityOnStart): on clients it is a puppet even before (or without) registration, so a
        /// denizen the host does not know about never runs a second, local AI against this player.
        /// </summary>
        private void HookEntityStart()
        {
            var gm = CL_GameManager.gMan;
            if (gm == null || gm == _hookedGMan || gm.gameEntityOnStart == null) return;
            _hookedGMan = gm;
            gm.gameEntityOnStart.Add(OnEntityStart);
        }

        private static void OnEntityStart(GameEntity e)
        {
            EntityKills.MarkStarted(e);
            if (!Net.Active || e == null) return;
            try { EntityNet.AttachFor(e); } catch (Exception ex) { CtLog.Debug("[Entities] attach on start: " + ex.Message); }
        }

        // ---------------------------------------------------------------- presentation events

        private static EntityNet Find(NetId id) => EntityNet.Resolve(id);

        private static void OnAttack(EntityAttackMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal) return;
            var net = Find(m.Id);
            if (net == null || net.HasAuthority || ctx.Sender != net.Authority) return;
            try { AttackPatches.Play(net, m.Attack); } catch (Exception e) { CtLog.Debug("[Entities] attack fx: " + e.Message); }
        }

        private static void OnHurt(EntityHurtMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal) return;
            var net = Find(m.Id);
            if (net == null || net.HasAuthority || net.Basic == null || net.Basic.dead) return;
            try
            {
                if (net.Basic.animator != null && !string.IsNullOrEmpty(net.Basic.animHurtTrigger)) net.Basic.animator.SetTrigger(net.Basic.animHurtTrigger);
                if (net.Basic.clipHandler != null) net.Basic.clipHandler.PlaySound(net.Basic.hurtSoundID);
            }
            catch { }
        }

        private static void OnTurretShot(TurretShotMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal) return;
            if (Find(m.Id) is TurretNet t && !t.HasAuthority) t.PlayShot();
        }

        private static void OnTickAttach(TickAttachMsg m, MessageContext ctx)
        {
            if (Find(m.Id) is TickNet t) t.PendingAttachUntil = Time.time + 3f;
        }
    }

    /// <summary>Static registration, the Entity spawn kind and the SpawnRouting handler.</summary>
    public static class EntitySpawns
    {
        public static int StaticRegistered, DynamicAnnounced, DynamicCreated, FactoryFailed;
        private static readonly Dictionary<string, GameObject> _prefabsByName = new Dictionary<string, GameObject>();
        private static float _nextPrefabScan;

        internal static void OnLevelIndexed(ushort level, Transform root)
        {
            if (root == null) return;
            foreach (var ge in root.GetComponentsInChildren<GameEntity>(true)) RegisterStatic(ge);
            foreach (var w in root.GetComponentsInChildren<DEN_Deathwall>(true))
            {
                if (!StaticIds.TryGet(w.transform, out var id)) continue;
                var n = DeathwallNet.Attach(w);
                if (!n.IsRegistered) Replicator.Register(n, id, NetConst.HostPeer);
            }
        }

        private static void RegisterStatic(GameEntity ge)
        {
            if (ge == null || !EntityFamilies.IsReplicated(EntityFamilies.Of(ge))) return;
            if (!StaticIds.TryGet(ge.transform, out var id)) return;
            var net = EntityNet.AttachFor(ge);
            if (net == null || net.IsRegistered) return;
            Replicator.Register(net, id, NetConst.HostPeer);
            StaticRegistered++;
            if (EntityKills.PendingLedger.Remove(id.Value) || (!Net.IsHost && EntityKills.StaticKillLedger.Contains(id.Value)))
            {
                EntityKills.StaticKillLedger.Add(id.Value);
                if (!ge.dead) EntityKills.ApplyRemoteKill(net, "", NetConst.InvalidPeer);
            }
        }

        internal static void RegisterExistingStatics()
        {
            foreach (var kv in LevelSpace.Levels)
                if (kv.Value != null && StaticIds.IsIndexed(kv.Key)) OnLevelIndexed(kv.Key, kv.Value);
        }

        internal static void OnLevelForgotten(ushort level)
        {
            if (!LevelSpace.TryGetLevel(level, out var root)) return;
            foreach (var n in root.GetComponentsInChildren<EntityNet>(true)) n.LevelDying = true;
        }

        /// <summary>Host: a runtime-spawned GameEntity (spawners, events, perks) becomes a dynamic replicated entity.</summary>
        internal static bool Route(GameObject go)
        {
            var ge = go != null ? go.GetComponent<GameEntity>() : null;
            if (ge == null || ge is ENT_Player) return false;
            if (!EntityFamilies.IsReplicated(EntityFamilies.Of(ge))) return false;
            var net = EntityNet.AttachFor(ge);
            if (net == null) return false;
            if (net.IsRegistered) return true;
            string pid = ge.entityPrefabID ?? "";
            string pname = ProjectileSync.PrefabName(go);
            string data = "";
            try { data = ge.GetEntitySaveData()?.entityData ?? ""; } catch { }
            NetSpawner.Announce(SpawnKinds.Entity, go, net, w =>
            {
                w.WriteString(pid, 96);
                w.WriteString(pname, 128);
                w.WriteString(data.Length > 2000 ? "" : data, 2048);
            });
            DynamicAnnounced++;
            return true;
        }

        /// <summary>Receiver: instantiate the same prefab at the level-local pose (runs under Net.Suppress()).</summary>
        internal static GameObject Factory(in SpawnInfo info, BitReader extra)
        {
            string pid = extra.ReadString(96);
            string pname = extra.ReadString(128);
            string data = extra.ReadString(2048);
            if (extra.Overflow) { FactoryFailed++; return null; }
            var prefab = ResolvePrefab(pid, pname);
            if (prefab == null) { FactoryFailed++; CtLog.Warn($"[Entities] cannot spawn entity '{pid}'/'{pname}': prefab not found"); return null; }
            if (!LevelSpace.TryToWorld(info.Level, info.LocalPosition, out var pos)) { FactoryFailed++; return null; }
            var rot = LevelSpace.RotToWorld(info.Level, info.Rotation);
            Transform parent = info.Level != LevelSpace.NoLevel && LevelSpace.TryGetLevel(info.Level, out var lt) ? lt : null;
            var go = UnityEngine.Object.Instantiate(prefab, pos, rot, parent);
            go.name = pname;
            var ge = go.GetComponent<GameEntity>();
            if (ge == null) { UnityEngine.Object.Destroy(go); FactoryFailed++; return null; }
            if (!string.IsNullOrEmpty(data))
            {
                try { ge.LoadEntitySaveData(new GameEntity.BaseEntitySaveData { entityID = pid, entityData = data }); }
                catch (Exception e) { CtLog.Debug("[Entities] entity save data: " + e.Message); }
            }
            if (EntityNet.AttachFor(ge) == null) CtLog.Debug($"[Entities] spawned {pname} is not a replicated family");
            DynamicCreated++;
            return go;
        }

        private static GameObject ResolvePrefab(string pid, string pname)
        {
            if (!string.IsNullOrEmpty(pname) && _prefabsByName.TryGetValue(pname, out var cached) && cached != null) return cached;
            if (!string.IsNullOrEmpty(pid) && pid != "entity")
            {
                try
                {
                    var a = CL_AssetManager.GetAssetGameObject(pid);
                    if (a != null && (string.IsNullOrEmpty(pname) || a.name == pname)) return a;
                }
                catch { }
            }
            if (string.IsNullOrEmpty(pname)) return null;
            if (Time.realtimeSinceStartup >= _nextPrefabScan)
            {
                _nextPrefabScan = Time.realtimeSinceStartup + 3f;
                foreach (var e in Resources.FindObjectsOfTypeAll<GameEntity>())
                {
                    if (e == null || e.gameObject.scene.IsValid() || e.transform.parent != null) continue; // prefab roots only
                    _prefabsByName[e.gameObject.name] = e.gameObject;
                }
            }
            if (_prefabsByName.TryGetValue(pname, out var p) && p != null) return p;
            if (!string.IsNullOrEmpty(pid) && pid != "entity") { try { return CL_AssetManager.GetAssetGameObject(pid); } catch { } }
            return null;
        }
    }

    /// <summary>JoinSync "entities" (order 50): kill ledger of static entities + death mass state.</summary>
    internal static class JoinStash
    {
        private static byte[] _mass;

        internal static void Write(BitWriter w)
        {
            var ledger = EntityKills.StaticKillLedger.ToList();
            w.WriteVarUInt((uint)ledger.Count);
            foreach (var v in ledger) w.WriteVarUInt(v);
            var m = MassNet.Instance;
            bool has = m != null && m.Floor != null;
            w.WriteBool(has);
            if (has)
            {
                var tmp = new BitWriter(64);
                m.WriteJoin(tmp);
                w.WriteBlob(tmp.ToArray());
            }
        }

        internal static void Read(BitReader r)
        {
            uint n = r.ReadVarUInt();
            if (n > 100000) return;
            for (uint i = 0; i < n && !r.Overflow; i++)
            {
                var id = new NetId(r.ReadVarUInt());
                if (!id.IsStatic) continue;
                EntityKills.StaticKillLedger.Add(id.Value);
                if (Replicator.TryGet(id, out var o) && o is EntityNet net) { if (net.Entity != null && !net.Entity.dead && !net.TakenLocally) EntityKills.ApplyRemoteKill(net, "", NetConst.InvalidPeer); }   // never a denizen item in our inventory
                else EntityKills.PendingLedger.Add(id.Value);
            }
            if (r.ReadBool())
            {
                _mass = r.ReadBlob(4096);
                if (MassNet.Instance != null) ApplyMass(MassNet.Instance);
            }
        }

        internal static void ApplyMass(MassNet m)
        {
            if (_mass == null || m == null || !Net.IsClient) return;
            try { m.ReadJoin(new BitReader(_mass)); } catch (Exception e) { CtLog.Debug("[Entities] join mass: " + e.Message); }
            _mass = null;
        }

        internal static void Clear() { _mass = null; }
    }

    /// <summary>Debug surface (picked up by the Dev module: static Describe()).</summary>
    public static partial class EntitiesDebug
    {
        public static string Describe()
        {
            var sb = new StringBuilder();
            var all = EntityNet.All.Where(n => n != null).ToList();
            sb.Append("entities ").Append(all.Count);
            foreach (var g in all.GroupBy(n => n.Family).OrderBy(g => g.Key))
                sb.Append(' ').Append(g.Key).Append('=').Append(g.Count());
            sb.Append(" | auth ").Append(all.Count(n => n.HasAuthority)).Append(" puppets ").Append(all.Count(n => n.IsPuppetNow))
              .Append(" unregistered ").Append(all.Count(n => !n.IsRegistered));
            sb.Append(" | statics ").Append(EntitySpawns.StaticRegistered).Append(" dyn+ ").Append(EntitySpawns.DynamicAnnounced)
              .Append(" dyn< ").Append(EntitySpawns.DynamicCreated).Append(" factoryFail ").Append(EntitySpawns.FactoryFailed);
            sb.Append(" | spawners announced ").Append(SpawnCapture.Announced).Append(" unrouted ").Append(SpawnCapture.Unrouted)
              .Append(" clientSkipped ").Append(SpawnCapture.Skipped);
            sb.Append(" | dmg req sent ").Append(EntityKills.RequestsSent).Append(" applied ").Append(EntityKills.RequestsApplied)
              .Append(" rejected ").Append(EntityKills.RequestsRejected).Append(" kills sent ").Append(EntityKills.KillsSent)
              .Append(" applied ").Append(EntityKills.KillsApplied).Append(" ledger ").Append(EntityKills.StaticKillLedger.Count)
              .Append(" pendingLedger ").Append(EntityKills.PendingLedger.Count);
            sb.Append(" | proj sent ").Append(ProjectileSync.Sent).Append(" recv ").Append(ProjectileSync.Received)
              .Append(" replicas ").Append(ProjectileSync.ReplicaCount).Append(" unknown ").Append(ProjectileSync.Unknown);
            sb.Append(" replicaHitsSkipped ").Append(ProjectileSync.ReplicaHitsSkipped);
            sb.Append(" | grip fwd ").Append(GripForward.Sent).Append(" applied ").Append(GripForward.Applied);
            sb.Append(" | explosions owned ").Append(Explosions.OwnedCount).Append(" echo ").Append(Explosions.EchoCount)
              .Append(" ambient ").Append(Explosions.AmbientCount);
            sb.Append(" | eggsack fwd ").Append(EggSacks.HitsForwarded).Append(" applied ").Append(EggSacks.HitsApplied);
            sb.Append(" | ").Append(BarnacleSync.Describe());
            sb.Append(" | ").Append(ProjectileSteering.Describe());
            sb.Append(" | turret carry sent ").Append(EntityNet.CarrySent).Append(" applied ").Append(EntityNet.CarryApplied)
              .Append(" rejected ").Append(EntityNet.CarryRejected);
            sb.Append(" | ").Append(VentBrain.Describe());
            sb.Append(" | ").Append(RideAuthority.Describe()).Append(" | ").Append(EntityPickups.Describe());
            sb.Append(" | retargets ").Append(Targeting.Retargets);
            int redirected = 0, kept = 0;
            lock (AIPlayerRewriter.Stats) foreach (var s in AIPlayerRewriter.Stats) { redirected += s.Redirected; kept += s.Kept; }
            sb.Append(" | AIPlayer sites ").Append(redirected).Append(" redirected / ").Append(kept).Append(" kept in ")
              .Append(AIPlayerRewriter.Stats.Count).Append(" methods");
            var m = MassNet.Instance;
            if (m != null && m.Floor != null)
            {
                var chased = MassControl.ChasedPlayer;
                sb.Append(" | mass y ").Append(m.Floor.transform.position.y.ToString("0.0"))
                  .Append(" speed ").Append(m.Floor.GetCurrentSpeed().ToString("0.00"))
                  .Append(" active ").Append(m.Floor.IsActive())
                  .Append(Net.IsClient ? (m.HasState ? " (replicated)" : " (no state yet)") : " (sim)")
                  .Append(" chases ").Append(chased != null ? chased.ToString() : "-")
                  .Append(" effects x").Append(MassControl.CombinedEffectMult.ToString("0.00"))
                  .Append(" reports ").Append(MassControl.ReportCount)
                  .Append(' ').Append(MassGate.Describe())
                  .Append(" rewrite: ").Append(MassTranspiler.Summary);
            }
            return sb.ToString();
        }

        /// <summary>Per-method transpiler coverage of the AIPlayer redirect.</summary>
        public static string Sites()
        {
            lock (AIPlayerRewriter.Stats) return string.Join("\n", AIPlayerRewriter.Stats.Select(s => s.ToString()));
        }
    }
}
