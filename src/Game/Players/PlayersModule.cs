using System.Text;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    /// <summary>
    /// Workstream D: players. PlayerRegistry maintenance (local + remotes), local pose/event sender, remote puppets
    /// (RemoteAvatar) and AI stand-ins (RemotePlayerProxy), proxy → owner forwarding, co-op death/spectate/respawn
    /// (DeathFlow, Spectator, Breakrooms), JoinSync provider "players" (order 15), nameplates + spectator HUD.
    /// </summary>
    public sealed class PlayersModule : CtModule
    {
        public override string Name => "Players";
        public override int Order => 10;

        public const string JoinSyncKey = "players";
        public const int JoinSyncOrder = 15;

        private GUIStyle _plate, _hud;

        public override void Init()
        {
            Net.On<PoseMsg>(RemotePlayers.OnPose);
            Net.On<TeleportedMsg>(RemotePlayers.OnTeleported);
            Net.On<HandEventMsg>(RemotePlayers.OnHandEvent);
            Net.On<HeldVisualMsg>(HeldItems.OnHeldVisual);
            Net.On<HandSkinMsg>(HandLook.OnSkin);
            Net.On<HandAnimMsg>(HandLook.OnAnim);
            try { HandConfig.Bind(Plugin.Instance != null ? Plugin.Instance.Config : null); }
            catch (System.Exception e) { CtLog.Warn("[Players] hand config: " + e.Message); }
            Interact.Items.RemoteItemUse += (peer, hand, kind, prefab) =>
            {
                if (kind == Interact.ItemUseKind.Use && RemotePlayers.All.TryGetValue(peer, out var user)) user.Avatar?.UseKick(hand);
            };
            Net.On<DamageTakenMsg>(RemotePlayers.OnDamageTaken);

            Net.On<DiedMsg>(DeathFlow.OnDied);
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
                w => { RosterEntry.WriteList(w, DeathFlow.BuildRoster()); HeldItems.WriteJoin(w); HandLook.WriteJoin(w); },
                r => { DeathFlow.ApplyRoster(RosterEntry.ReadList(r)); HeldItems.ReadJoin(r); HandLook.ReadJoin(r); });

            LocalPlayerSync.UpdateRegistry(); // the local entry exists in single player too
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
            RemotePlayers.Clear();
            LocalPlayerSync.UpdateRegistry();
        }

        public override void OnPeerJoined(NetPeerInfo peer)
        {
            if (peer == null || peer.Id == Net.LocalPeer) return;
            RemotePlayers.GetOrAdd(peer.Id);
            LocalPlayerSync.ForceResend(); // newcomer needs our held items + a keyframe now
        }

        public override void OnPeerLeft(NetPeerInfo peer)
        {
            if (peer == null) return;
            CtLog.Info($"[Players] {peer.Name} left");
            RemotePlayers.Remove(peer.Id);
            DeathFlow.OnPeerLeft(peer.Id);
        }

        public override void OnSceneLoaded(string sceneName)
        {
            RemotePlayers.OnSceneChanged();
            Spectator.Reset();
            DeathFlow.ResetRun();
            LocalPlayerSync.ResetRun();
        }

        public override void Update()
        {
            LocalPlayerSync.UpdateRegistry();
            if (!Net.Active) return;
            RemotePlayers.Tick(Time.deltaTime);
            Spectator.Update();
            DeathFlow.TickLocal();
            DeathFlow.TickHost();
        }

        public override void LateUpdate()
        {
            if (!Net.Active)
            {
                DeathFlow.TickLocal(); // resolves "session ended while dead" once Net.Active is false
                return;
            }
            LocalPlayerSync.TickSend();
            RemoteHands.LateTick();
            Spectator.LateUpdate();
        }

        // ---------------- IMGUI: nameplates + spectator HUD ----------------

        private float _plateScale;

        public override void OnGUI()
        {
            if (!Net.Active || ENT_Player.playerObject == null) return;
            float ui = Mathf.Max(1f, Screen.height / 1080f); // fixed pixel sizes were unreadable at 4K
            if (_plate == null || _plateScale != ui)
            {
                _plateScale = ui;
                _plate = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontSize = Mathf.RoundToInt(18 * ui), fontStyle = FontStyle.Bold };
                _hud = new GUIStyle(GUI.skin.box) { alignment = TextAnchor.MiddleCenter, fontSize = Mathf.RoundToInt(18 * ui), wordWrap = true };
            }
            var cam = Camera.main;
            if (cam != null)
            {
                foreach (var rp in RemotePlayers.All.Values)
                {
                    if (rp.Avatar == null || !rp.Avatar.Visible) continue;
                    Vector3 head = rp.Avatar.HeadPosition + Vector3.up * 0.45f;
                    Vector3 sp = cam.WorldToScreenPoint(head);
                    if (sp.z <= 0.1f || sp.z > 120f) continue;
                    string label = rp.Name;
                    string items = HeldItems.Label(rp);
                    if (items.Length > 0) label += "\n<size=11>" + items + "</size>";
                    var col = RemoteAvatar.PeerColors[rp.Peer % RemoteAvatar.PeerColors.Length];
                    float y = Screen.height - sp.y;
                    var rect = new Rect(sp.x - 160f * ui, y - 40f * ui, 320f * ui, 60f * ui);
                    _plate.richText = true;
                    GUI.color = Color.black; GUI.Label(new Rect(rect.x + 1, rect.y + 1, rect.width, rect.height), label, _plate);
                    GUI.color = col; GUI.Label(rect, label, _plate);
                }
                GUI.color = Color.white;
            }

            if (Spectator.InKillcam)
            {
                string cause = Killcam.DeathMessage ?? "";
                string by = Killcam.KillerName != null ? "Killed by " + Killcam.KillerName : "";
                string detail = cause.Length > 0 && by.Length > 0 ? cause + "\n" + by : cause + by;
                string text = $"YOU DIED\n{detail}\n<size={Mathf.RoundToInt(13 * ui)}>[Space / LMB to skip]</size>";
                _hud.richText = true;
                GUI.Box(new Rect(Screen.width * 0.5f - 280f * ui, 24f * ui, 560f * ui, 100f * ui), text, _hud);
            }
            else if (Spectator.Active && !DeathFlow.GameOverRan)
            {
                string who = Spectator.TargetName != null ? "Spectating " + Spectator.TargetName : "No living teammate to watch";
                string respawn = DeathFlow.HasPendingRespawn
                    ? "Respawning at the next breakroom as soon as it is loaded..."
                    : "Waiting for the next breakroom above you to be generated...";
                string text = $"YOU DIED  ({DeathFlow.DeadSeconds:0}s)\n{who}   [LMB / RMB or Q / E to switch]\n{respawn}";
                GUI.Box(new Rect(Screen.width * 0.5f - 280f * ui, 24f * ui, 560f * ui, 80f * ui), text, _hud);
            }
        }
    }

    /// <summary>Debug surface for the UI / DevModule self-test.</summary>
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
