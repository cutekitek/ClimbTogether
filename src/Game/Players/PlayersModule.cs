using System.Text;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    public sealed class PlayersModule : CtModule
    {
        public override string Name => "Players";
        public override int Order => 10;

        public const string JoinSyncKey = "players";
        public const int JoinSyncOrder = 15;

        public override void Init()
        {
            Net.On<PoseMsg>(RemotePlayers.OnPose);
            Net.On<TeleportedMsg>(RemotePlayers.OnTeleported);
            Net.On<HandEventMsg>(RemotePlayers.OnHandEvent);
            Net.On<HeldVisualMsg>(HeldItems.OnHeldVisual);
            Net.On<ItemSoundMsg>(ItemSounds.OnItemSound);
            Net.On<CharacterMsg>(CharacterChoice.OnCharacter);
            Net.On<HandActionMsg>(HandActionSync.OnAction);
            CharacterChoice.Bind();
            DeathDrops.Setting.Bind();
            Pvp.Setting.Bind();
            GrappleHooks.Init();
            Diagnostics.Register("Pvp", Pvp.Describe);
            Diagnostics.Register("Hook", GrappleHooks.Describe);
            Interact.Items.RemoteItemUse += (peer, hand, kind, prefab) =>
            {
                if (kind == Interact.ItemUseKind.Use && RemotePlayers.All.TryGetValue(peer, out var user)) user.Avatar?.UseKick(hand);
            };
            Net.On<DamageTakenMsg>(RemotePlayers.OnDamageTaken);

            Net.On<DiedMsg>(DeathFlow.OnDied);
            Net.On<DiedMsg>(Ragdolls.OnDied);
            Net.On<RespawnedMsg>(DeathFlow.OnRespawned);
            Net.On<RespawnAssignMsg>(DeathFlow.OnRespawnAssign);
            Net.On<RosterMsg>(DeathFlow.OnRoster);
            Net.On<GameOverMsg>(DeathFlow.OnGameOver);

            Net.On<ProxyHitMsg>(LocalPlayerSync.OnProxyHit);
            Net.On<ProxyForceMsg>(LocalPlayerSync.OnProxyForce);
            Net.On<ProxyGrappleMsg>(LocalPlayerSync.OnProxyGrapple);
            Net.On<ProxyEffectMsg>(LocalPlayerSync.OnProxyEffect);
            Net.On<ProxyBuffMsg>(LocalPlayerSync.OnProxyBuff);
            Net.On<ProxyKillMsg>(LocalPlayerSync.OnProxyKill);

            JoinSync.Register(JoinSyncKey, JoinSyncOrder,
                w => { RosterEntry.WriteList(w, DeathFlow.BuildRoster()); HeldItems.WriteJoin(w); },
                r => { DeathFlow.ApplyRoster(RosterEntry.ReadList(r)); HeldItems.ReadJoin(r); });

            LocalPlayerSync.UpdateRegistry();
        }

        public override void OnSessionStarted()
        {
            LocalPlayerSync.UpdateRegistry();
            foreach (var p in Net.Peers) if (p.Id != Net.LocalPeer) RemotePlayers.GetOrAdd(p.Id);
            LocalPlayerSync.ForceResend();
        }

        public override void OnSessionEnded(string reason)
        {
            DeathFlow.OnSessionEnded();
            Ragdolls.Clear();
            RemotePlayers.Clear();
            GrappleHooks.Reset();
            TakeOverGuard.Clear();
            LocalPlayerSync.UpdateRegistry();
        }

        public override void OnPeerJoined(NetPeerInfo peer)
        {
            if (peer == null || peer.Id == Net.LocalPeer) return;
            RemotePlayers.GetOrAdd(peer.Id);
            LocalPlayerSync.ForceResend();
        }

        public override void OnPeerLeftRun(NetPeerInfo peer)
        {
            if (peer == null) return;
            CtLog.Info($"[Players] {peer.Name} left the run");
            RemotePlayers.Remove(peer.Id);
            GrappleHooks.OnPeerLeft(peer.Id);
            DeathFlow.OnPeerLeft(peer.Id);
        }

        public override void OnSceneLoaded(string sceneName)
        {
            RemotePlayers.OnSceneChanged();
            GrappleHooks.Reset();
            Spectator.Reset();
            Ragdolls.Clear();
            TakeOverGuard.Clear();
            DeathFlow.ResetRun();
            LocalPlayerSync.ResetRun();
        }

        public override void Update()
        {
            LocalPlayerSync.UpdateRegistry();
            if (!Net.Active) return;
            RemotePlayers.Tick(Time.deltaTime);
            GrappleHooks.Tick();
            Spectator.Update();
            DeathFlow.TickLocal();
            DeathFlow.TickHost();
        }

        public override void LateUpdate()
        {
            if (!Net.Active)
            {
                DeathFlow.TickLocal();
                return;
            }
            LocalPlayerSync.TickSend();
            RemotePlayers.LateTick();
            Ragdolls.Tick();
            Entities.GrappleTether.LateTick();
            GrappleHooks.LateTick();
            Spectator.LateUpdate();
        }
    }


    public static class PlayersDebug
    {
        public static string Describe()
        {
            var sb = new StringBuilder();
            sb.Append("players=").Append(PlayerRegistry.All.Count).Append(" alive=").Append(PlayerRegistry.AliveCount);
            foreach (var e in PlayerRegistry.All)
            {
                sb.Append(" [").Append(e.Peer).Append(':').Append(e.Name);
                if (e.IsLocal) sb.Append("(me)");
                if (!e.InRun) sb.Append(" not-in-run");
                sb.Append(e.Alive ? " alive" : " DEAD");
                sb.Append(" lvl=").Append(e.Level);
                sb.Append(" y=").Append(e.Position.y.ToString("0.0"));
                if (!e.IsLocal && RemotePlayers.All.TryGetValue(e.Peer, out var rp))
                    sb.Append(rp.Resolved ? " placed" : " unplaced").Append(" buf=").Append(rp.Buffer.Count);
                if (Net.IsHost && DeathFlow.IsHostDead(e.Peer)) sb.Append(DeathFlow.IsHostAssigned(e.Peer) ? " respawn-assigned" : " awaiting-breakroom");
                sb.Append(']');
            }
            if (Spectator.InKillcam) sb.Append(" killcam(").Append(Killcam.KillerName ?? "-").Append(')');
            sb.Append(" held=").Append(HeldItems.Local[0].Prefab).Append('|').Append(HeldItems.Local[1].Prefab);
            if (HeldItems.Local[0].LampOn || HeldItems.Local[1].LampOn || HeldItems.Local[HeldItems.BodySlot].LampOn) sb.Append("(lamp)");
            if (Spectator.Active) sb.Append(" spectating=").Append(Spectator.TargetName ?? "-").Append(DeathFlow.HasPendingRespawn ? " pending-respawn" : "");
            sb.Append(" nextBreakroom=").Append(Breakrooms.NextAboveLocal());
            if (DeathFlow.GameOverRan) sb.Append(" GAMEOVER");
            return sb.ToString();
        }
    }
}
