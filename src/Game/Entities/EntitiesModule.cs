using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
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
            Net.On<EntityForceMsg>(EntityForce.OnMessage);
            Net.On<EntitySoundMsg>(EntitySounds.OnMessage);
            Net.On<EntityFireMsg>(EntityFire.OnMessage);
            Net.On<EntityAttackMsg>(OnAttack);
            Net.On<EntityHurtMsg>(OnHurt);
            Net.On<TurretShotMsg>(OnTurretShot);
            Net.On<ProjectileMsg>(ProjectileSync.OnMessage);
            Net.On<MassReportMsg>(MassControl.OnReport);
            Net.On<MassChaseMsg>(MassAbyss.OnChaseMsg);
            Net.On<MassCommandMsg>(MassGate.OnCommand);
            Net.On<MassEventMsg>(MassGate.OnEventMsg);
            Net.On<TickAttachMsg>(OnTickAttach);
            HopperThief.Init();
            Net.On<GripHitMsg>(GripForward.OnMessage);
            Net.On<EggSackMsg>(EggSacks.OnMessage);
            Net.On<TongueHitMsg>(BarnacleSync.OnTongueHitMsg);
            Net.On<TongueReleaseMsg>(BarnacleSync.OnReleaseMsg);
            Net.On<ProjectilePoseMsg>(ProjectileSync.OnPose);
            Net.On<ProjectileEndMsg>(ProjectileSync.OnEnd);
            ProjectileHolds.Init();
            Net.On<TurretCarryMsg>(EntityNet.OnCarryMsg);
            Net.On<VentVictimMsg>(VentBrain.OnVictimMsg);
            Net.On<VentReleaseMsg>(VentBrain.OnReleaseMsg);
            Net.On<GantryBatteryMsg>(EntityPickups.OnBatteryMsg);
            Net.On<EntityTakenMsg>(EntityPickups.OnTakenMsg);
            Net.On<EntityHarvestedMsg>(Harvests.OnMessage);
            Net.On<ItemStuckMsg>(StuckItems.OnMessage);
            RoachSync.Init();
            MotherSync.Init();
            RatKingSync.Init();
            PseudopodSync.Init();
            RoachCounter.Init();

            NetSpawner.RegisterKind(SpawnKinds.Entity, EntitySpawns.Factory);
            SpawnRouting.Register(50, EntitySpawns.Route);
            JoinSync.Register("entities", 50, JoinStash.Write, JoinStash.Read);

            StaticIds.LevelIndexed += EntitySpawns.OnLevelIndexed;
            StaticIds.LevelIndexed += MotherSync.OnLevelIndexed;
            StaticIds.LevelForgotten += EntitySpawns.OnLevelForgotten;
            StaticIds.LevelForgotten += OnLevelForgotten;
        }

        public override void Update()
        {
            AIPlayer.Tick(Time.deltaTime);
            HopperThief.Tick();
            HookEntityStart();
            MassNet.Ensure();
            if (Net.IsHost) MassControl.HostUpdate();
            else if (Net.IsClient) MassRun.ClientTick();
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
            EntityPickups.Clear();
            Harvests.Clear();
            ProjectileSync.Clear();
            Targeting.Clear();
            Explosions.Clear();
            EntitySounds.Clear();
            RoachSync.Clear();
            MotherSync.Clear();
            RoachCounter.Clear();
            EncounterZones.Clear();
            EntityKills.Clear();
            AIPlayer.Clear();
            MassRun.OnSceneLoaded(sceneName);
        }

        public override void OnSessionStarted()
        {
            EntityKills.Clear();
            MassControl.Clear();
            AIPlayer.Clear();
        }

        public override void OnSessionEnded(string reason)
        {
            EntityKills.Clear();
            MassControl.Clear();
            ProjectileSync.Clear();
            SpawnCapture.Clear();
            JoinStash.Clear();
            AIPlayer.Clear();
            Targeting.Clear();
            Explosions.Clear();
            RoachSync.Clear();
            MotherSync.Clear();
            RoachCounter.Clear();
            EncounterZones.Clear();
            ProxyContact.Clear();
            EntityPickups.Clear();
            Harvests.Clear();
            HopperThief.Clear();
            MassRun.Reset();
        }

        public override void OnPeerLeftRun(NetPeerInfo peer)
        {
            MassControl.ForgetPeer(peer.Id);
        }

        private static void OnLevelForgotten(ushort level)
        {
            MassScopes.Prune();
            if (!Net.IsHost) return;
            EntityKills.ForgetLevel(level);
            EntityPickups.ForgetLevel(level);
            Harvests.ForgetLevel(level);
        }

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
            sb.Append(" | pushes sent ").Append(EntityForce.Sent).Append(" applied ").Append(EntityForce.Applied).Append(" rejected ").Append(EntityForce.Rejected);
            sb.Append(" | ").Append(EntitySounds.Describe());
            sb.Append(" | proj sent ").Append(ProjectileSync.Sent).Append(" recv ").Append(ProjectileSync.Received)
              .Append(" replicas ").Append(ProjectileSync.ReplicaCount).Append(" unknown ").Append(ProjectileSync.Unknown);
            sb.Append(" replicaHitsSkipped ").Append(ProjectileSync.ReplicaHitsSkipped).Append(" | ").Append(ProjectileHolds.Describe());
            sb.Append(" | grip fwd ").Append(GripForward.Sent).Append(" applied ").Append(GripForward.Applied);
            sb.Append(" | explosions owned ").Append(Explosions.OwnedCount).Append(" echo ").Append(Explosions.EchoCount)
              .Append(" ambient ").Append(Explosions.AmbientCount);
            sb.Append(" | eggsack fwd ").Append(EggSacks.HitsForwarded).Append(" applied ").Append(EggSacks.HitsApplied);
            sb.Append(" | ").Append(BarnacleSync.Describe());
            sb.Append(" | ").Append(ProjectileSteering.Describe());
            sb.Append(" | turret carry sent ").Append(EntityNet.CarrySent).Append(" applied ").Append(EntityNet.CarryApplied)
              .Append(" rejected ").Append(EntityNet.CarryRejected);
            sb.Append(" | ").Append(VentBrain.Describe());
            sb.Append(" | ").Append(RideAuthority.Describe()).Append(" | ").Append(EntityPickups.Describe()).Append(" | ").Append(HopperThief.Describe());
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

        public static string Sites()
        {
            lock (AIPlayerRewriter.Stats) return string.Join("\n", AIPlayerRewriter.Stats.Select(s => s.ToString()));
        }
    }
}
