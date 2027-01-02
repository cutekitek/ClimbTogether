using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    internal static class DeathFlow
    {
        public const float RespawnFallbackSeconds = 25f;
        public const float GameOverConfirmSeconds = 1.0f;

        private sealed class DeadInfo
        {
            public string Type = "";
            public ushort Level;
            public Vector3 Local;
            public bool Assigned, TeamRevive;
            public ushort AssignedLevel;
            public float Since = Time.unscaledTime;
            public float AdminUntil;
            public int Paid;
        }

        private static readonly Dictionary<byte, DeadInfo> _dead = new Dictionary<byte, DeadInfo>();
        private static float _nextHostCheck;
        private static float _allDeadSince = -1f;
        private static bool _gameOverSent;

        private static string _localDeathType = "";
        private static bool _hasPending;
        private static RespawnAssignMsg _pending;
        private static float _pendingSince;
        private static float _deadSince;
        private static bool _gameOverRan;
        private static bool _vanillaDieOnSessionEnd;
        private static string _deferredGameOver;

        public static bool LocalDead => Spectator.Active;
        public static bool HasPendingRespawn => _hasPending;

        public static bool TryGetPendingWorld(out Vector3 world)
        {
            world = default;
            return _hasPending && LevelSpace.TryToWorld(_pending.Level, _pending.LocalPos, out world);
        }
        public static bool GameOverRan => _gameOverRan;
        public static float DeadSeconds => Spectator.Active ? Time.unscaledTime - _deadSince : 0f;
        public static int HostDeadCount => _dead.Count;
        public static bool IsHostDead(byte peer) => _dead.ContainsKey(peer);
        public static bool IsHostAssigned(byte peer) => _dead.TryGetValue(peer, out var d) && d.Assigned;
        public static float HostDeadSeconds(byte peer) => _dead.TryGetValue(peer, out var d) ? Time.unscaledTime - d.Since : 0f;


        private static Func<Vector3?> _forcedSpot;
        private static float _forcedYaw, _forcedSince;

        internal static void MarkAdminRespawn(byte peer)
        {
            if (_dead.TryGetValue(peer, out var d)) { d.Assigned = true; d.AdminUntil = Time.unscaledTime + 20f; d.Paid = 0; }
        }

        internal static void SetRespawnPaid(byte peer, int cost)
        {
            if (_dead.TryGetValue(peer, out var d)) d.Paid = cost;
        }

        internal static bool ForceRespawn(Func<Vector3?> spot, float yaw)
        {
            if (!Spectator.Active || _gameOverRan || spot == null) return false;
            _forcedSpot = spot; _forcedYaw = yaw; _forcedSince = Time.unscaledTime;
            CtLog.Info("[Players] forced respawn requested (admin)");
            return true;
        }


        internal static Func<bool> TryTeamRevive;

        private static float _teamReviveUntil;

        internal static void HoldTeamRevive(float seconds) => _teamReviveUntil = Time.unscaledTime + seconds;

        internal static bool TeamRevivePending
        {
            get { foreach (var d in _dead.Values) if (d.TeamRevive) return true; return false; }
        }

        private const float MassBelowRespawn = 30f;
        private const float MinMassBelowRespawn = 15f;

        internal static void AssignAllDead(ushort level, Vector3 local, float yaw, bool exact = false, float massBelow = MassBelowRespawn)
        {
            _teamReviveUntil = Time.unscaledTime + 45f;
            int n = 0;
            float lowest = float.MaxValue;
            foreach (var kv in new List<KeyValuePair<byte, DeadInfo>>(_dead))
            {
                var d = kv.Value;
                ushort lvl = level; Vector3 loc = local; float y = yaw;
                if (lvl == 0 && !Breakrooms.TryFindAbove(d.Level, d.Local, out lvl, out loc, out y)) { lvl = d.Level; loc = d.Local; y = 0f; }
                if (exact && lvl == level) loc = SpreadSpot(lvl, loc, n++);
                if (!exact && TryRespawnHeight(lvl, loc, out float height)) lowest = Mathf.Min(lowest, height);
                d.Assigned = true; d.TeamRevive = true; d.AssignedLevel = lvl; d.AdminUntil = 0f;
                var msg = new RespawnAssignMsg { Level = lvl, LocalPos = loc, Yaw = y, Exact = exact && lvl == level };
                if (kv.Key == Net.LocalPeer) ApplyAssignment(msg);
                else Net.Send(in msg, Target.ToPeer(kv.Key), Delivery.Reliable);
                CtLog.Info($"[Players] peer {kv.Key}: team revive, respawn in level {lvl}");
            }
            if (lowest < float.MaxValue) LowerMass(lowest - Mathf.Max(massBelow, MinMassBelowRespawn));
            BroadcastRoster();
        }

        private static bool TryRespawnHeight(ushort level, Vector3 local, out float y)
        {
            y = 0f;
            if (level != LevelSpace.NoLevel && LevelSpace.TryGetLevel(level, out var root))
            {
                var ml = root.GetComponent<M_Level>();
                if (ml != null) { y = Breakrooms.SpawnPoint(ml, out _).y; return true; }
            }
            if (!LevelSpace.TryToWorld(level, local, out var world)) return false;
            y = world.y;
            return true;
        }

        private static void LowerMass(float worldY)
        {
            var f = DEN_DeathFloor.instance;
            if (f == null || f.transform.position.y <= worldY) return;
            CtLog.Info($"[Players] team revive: mass lowered from y {f.transform.position.y:0.0} to {worldY:0.0}, below the respawn spots");
            try
            {
                f.StopAllCoroutines();
                Entities.MassGate.Recentering(f) = false;
                Entities.MassGate.Session(MassCmd.SetHeight, worldY - LevelSpace.WorldOffset().y);
            }
            catch (Exception e) { CtLog.Warn("[Players] lowering the mass: " + e.Message); }
        }

        private static Vector3 SpreadSpot(ushort level, Vector3 local, int i)
        {
            var spot = local + SpreadOffset(i);
            return LevelSpace.TryToWorld(level, spot, out var world) && SpawnPlacement.TryStandNear(world, out _, out _, 0.2f, 2f) ? spot : local;
        }

        private static Vector3 SpreadOffset(int i)
        {
            if (i == 0) return Vector3.zero;
            float a = i * 2.39996f;
            return new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * 0.7f;
        }

        public static void ResetRun()
        {
            _dead.Clear(); _allDeadSince = -1f; _gameOverSent = false; RespawnRule.Clear();
            _hasPending = false; _gameOverRan = false; _localDeathType = ""; _deferredGameOver = null; _forcedSpot = null; _teamReviveUntil = 0f;
            foreach (var p in PlayerRegistry.All) p.DeathLevel = LevelSpace.NoLevel;
        }


        private static ushort _nextDeathLevel = LevelSpace.NoLevel;
        private static Vector3 _nextDeathLocal;

        internal static void SetNextDeathSpot(ushort level, Vector3 local) { _nextDeathLevel = level; _nextDeathLocal = local; }

        public static void OnLocalDeath(ENT_Player p, string type, Damageable.DamageInfo killInfo = null)
        {
            if (p == null || Spectator.Active || _gameOverRan) return;
            _localDeathType = type ?? "";
            ushort lvl = LevelSpace.ToLocal(p.transform.position, out var local);
            if (_nextDeathLevel != LevelSpace.NoLevel) { lvl = _nextDeathLevel; local = _nextDeathLocal; _nextDeathLevel = LevelSpace.NoLevel; }
            CtLog.Info($"[Players] local player died ({type}) in level {lvl}; spectating until respawn");
            int dropped = DeathDrops.DropAll(p, _localDeathType);
            try { p.KillEffects(type ?? ""); } catch { }
            _hasPending = false;
            _deadSince = Time.unscaledTime;
            Entities.TickNet.DetachFromLocal();
            Spectator.Begin(p, _localDeathType, killInfo);
            Net.Send(new DiedMsg { Type = _localDeathType, Level = lvl, LocalPos = local }, Target.All, Delivery.Reliable);
            if (dropped > 0) Rejoin.ReportNow();
            LeaveChamber(p);
        }

        private static void LeaveChamber(ENT_Player p)
        {
            var wl = WorldLoader.instance;
            if (wl == null || wl.gameObject.activeInHierarchy) return;
            Vector3 spot = p.transform.position;
            var facing = p.transform.rotation;
            try { CL_GameManager._onPlayerDeath?.Invoke(); }
            catch (Exception e) { CtLog.Error("[Players] leaving the chamber on death", e); }
            p.Teleport(spot, facing);
            CtLog.Info($"[Players] died in a chamber: world {(wl.gameObject.activeInHierarchy ? "shown again" : "still hidden")}");
        }

        public static void OnRespawnAssign(RespawnAssignMsg m, MessageContext ctx)
        {
            if (!ctx.FromHost) return;
            ApplyAssignment(m);
        }

        private static void ApplyAssignment(RespawnAssignMsg m)
        {
            if (!Spectator.Active) return;
            _pending = m; _hasPending = true; _pendingSince = Time.unscaledTime;
            CtLog.Info($"[Players] respawn assigned: breakroom level {m.Level}");
        }

        public static void TickLocal()
        {
            if (_vanillaDieOnSessionEnd && !Net.Active)
            {
                _vanillaDieOnSessionEnd = false;
                var gm = CL_GameManager.gMan;
                var p = ENT_Player.playerObject;
                if (gm != null && p != null && p.dead && CL_GameManager.gamemode != null && !CL_GameManager.runHasEnded)
                {
                    CtLog.Info("[Players] session ended while dead: vanilla death flow");
                    try { gm.Die(_localDeathType); }
                    catch (Exception e) { CtLog.Warn("[Players] vanilla death flow after the session ended: " + e.Message); }
                }
            }
            if (_deferredGameOver != null && !Spectator.InKillcam)
            {
                string type = _deferredGameOver;
                _deferredGameOver = null;
                Spectator.End();
                RunVanillaGameOver(type);
                return;
            }
            if (_forcedSpot != null)
            {
                if (!Spectator.Active || _gameOverRan) { _forcedSpot = null; return; }
                if (Spectator.InKillcam) Killcam.Finish();
                var fp = ENT_Player.playerObject;
                Vector3? spot = null;
                try { spot = _forcedSpot(); } catch (Exception e) { CtLog.Warn("[Players] forced respawn spot: " + e.Message); }
                if (fp != null && spot.HasValue) { _forcedSpot = null; _hasPending = false; Respawn(fp, spot.Value, _forcedYaw); return; }
                if (Time.unscaledTime - _forcedSince > 15f) { _forcedSpot = null; CtLog.Warn("[Players] forced respawn: the spot never became available here"); }
                return;
            }
            if (!Spectator.Active || !_hasPending || Spectator.InKillcam) return;
            var player = ENT_Player.playerObject;
            if (player == null) return;
            if (LevelSpace.TryGetLevel(_pending.Level, out var levelRoot) && levelRoot.gameObject.activeInHierarchy
                && LevelSpace.TryToWorld(_pending.Level, _pending.LocalPos, out var world))
            {
                var ml = levelRoot.GetComponent<M_Level>();
                float yaw = _pending.Yaw;
                if (ml != null && !_pending.Exact) { world = Breakrooms.SpawnPoint(ml, out var anchor); if (anchor != null) yaw = anchor.eulerAngles.y + 180f; }
                else if (_pending.Exact) yaw += levelRoot.eulerAngles.y;
                bool exact = _pending.Exact;
                Respawn(player, world, yaw);
                if (exact) ResetTravelCheckpoint(player);
            }
            else if (Time.unscaledTime - _pendingSince > RespawnFallbackSeconds && Spectator.Target != null && Spectator.Target.Resolved)
            {
                CtLog.Warn($"[Players] breakroom level {_pending.Level} never loaded here; respawning at {Spectator.Target.Name}");
                Respawn(player, Spectator.Target.WorldPos + Vector3.up * 0.2f, Spectator.Target.Current.Yaw);
            }
        }

        private static void Respawn(ENT_Player p, Vector3 world, float yaw)
        {
            _hasPending = false;
            Spectator.End();
            try
            {
                TakeOverGuard.ReleaseAll();
                p.Revive();
                if (CL_GameManager.gMan != null) CL_GameManager.gMan.lockPlayer = false;
                p.GetTagger()?.RemoveTag("Dead");
                p.Teleport(world, Quaternion.Euler(0f, yaw, 0f));
                p.SetPlayerRotation(new Vector3(0f, yaw, 0f));
                p.AddGripStrength(20f);
                var ui = CL_GameManager.gMan != null ? CL_GameManager.gMan.uiMan : null;
                if (ui != null)
                {
                    ui.SetVignetteTarget("bloodied", 0f);
                    try { HarmonyLib.AccessTools.Method(typeof(CL_UIManager), "ResetVignettes")?.Invoke(ui, null); } catch { }
                }
            }
            catch (Exception e) { CtLog.Error("[Players] respawn", e); }
            TeamRevive.OnLocalRespawned(p);
            LocalPlayerSync.ForceResend();
            ushort lvl = LevelSpace.ToLocal(p.transform.position, out var local);
            CtLog.Info($"[Players] respawned at breakroom (level {lvl})");
            Net.Send(new RespawnedMsg { Level = lvl, LocalPos = local }, Target.All, Delivery.Reliable);
        }

        private static void ResetTravelCheckpoint(ENT_Player p) => SetTravel(p, TeamRevive.SavedTravel >= 0f ? TeamRevive.SavedTravel : CL_GameManager.GetPlayerLastTravelDistance());

        internal static void SetTravel(ENT_Player p, float travel)
        {
            var gm = CL_GameManager.gMan;
            if (gm == null || p == null) return;
            try { gm.ResetPlayerDistanceCheckPosition(p.transform.position, travel, 0f, 1f, gm.GetPlayerBestTravelDistance()); }
            catch (Exception e) { CtLog.Warn("[Players] setting the climbed distance: " + e.Message); }
        }

        public static void OnSuppressedDie(string type)
        {
            var p = ENT_Player.playerObject;
            if (!Spectator.IsOutOfPlay(p) && !_gameOverRan) p.Kill(type ?? "");
        }

        public static void OnSessionEnded()
        {
            if (Spectator.Active)
            {
                Spectator.End();
                _vanillaDieOnSessionEnd = true;
            }
            _hasPending = false; _deferredGameOver = null; _gameOverRan = false; _forcedSpot = null; _teamReviveUntil = 0f;
            _dead.Clear(); _gameOverSent = false; _allDeadSince = -1f; RespawnRule.Clear();
            foreach (var p in PlayerRegistry.All) p.DeathLevel = LevelSpace.NoLevel;
        }


        public static void OnDied(DiedMsg m, MessageContext ctx)
        {
            if (Net.IsHost && !ctx.IsLocal && Net.GetPeer(ctx.Sender) is NetPeerInfo info && !info.InGame)
            {
                CtLog.Info($"[Players] #{ctx.Sender} died ({m.Type}) while loading the new run: ignored (previous run)");
                return;
            }
            var e = PlayerRegistry.Get(ctx.Sender);
            if (e != null) { e.Alive = false; e.DeathLevel = m.Level; }
            if (!ctx.IsLocal) CtLog.Info($"[Players] {e?.Name ?? ("#" + ctx.Sender)} died ({m.Type})");
            if (!Net.IsHost) return;
            _dead[ctx.Sender] = new DeadInfo { Type = m.Type ?? "", Level = m.Level, Local = m.LocalPos };
            _nextHostCheck = 0f;
            BroadcastRoster();
        }

        public static void OnRespawned(RespawnedMsg m, MessageContext ctx)
        {
            var e = PlayerRegistry.Get(ctx.Sender);
            if (e != null) { e.Alive = true; e.DeathLevel = LevelSpace.NoLevel; }
            if (!Net.IsHost) return;
            _dead.Remove(ctx.Sender);
            RespawnRule.Forget(ctx.Sender);
            _allDeadSince = -1f;
            BroadcastRoster();
        }

        public static void OnGameOver(GameOverMsg m, MessageContext ctx)
        {
            if (!ctx.FromHost || _gameOverRan) return;
            _gameOverRan = true;
            _hasPending = false;
            TeamRevive.OnGameOver();
            string type = string.IsNullOrEmpty(m.Type) ? _localDeathType : m.Type;
            CtLog.Info("[Players] all players are dead: game over");
            if (Spectator.InKillcam) { _deferredGameOver = type ?? ""; return; }
            Spectator.End();
            RunVanillaGameOver(type);
        }

        public static void OnRoster(RosterMsg m, MessageContext ctx)
        {
            if (!ctx.FromHost || ctx.IsLocal) return;
            ApplyRoster(m.Entries);
        }

        public static void ApplyRoster(List<RosterEntry> entries)
        {
            if (entries == null) return;
            foreach (var r in entries)
            {
                if (r.Peer == Net.LocalPeer) continue;
                var rp = RemotePlayers.GetOrAdd(r.Peer);
                if (rp == null) continue;
                var e = PlayerRegistry.Get(r.Peer);
                if (e != null) { e.Alive = r.Alive; if (r.Alive) e.DeathLevel = LevelSpace.NoLevel; }
            }
        }

        public static List<RosterEntry> BuildRoster()
        {
            var list = new List<RosterEntry>();
            foreach (var p in Net.Peers)
            {
                if (list.Count >= NetConst.MaxPlayers) break;
                if (!p.IsLocal && !p.InRun) continue;
                list.Add(new RosterEntry { Peer = p.Id, Alive = !_dead.ContainsKey(p.Id), RespawnAssigned = IsHostAssigned(p.Id) });
            }
            return list;
        }

        private static void BroadcastRoster()
        {
            if (!Net.IsHost) return;
            Net.Send(new RosterMsg { Entries = BuildRoster() }, Target.Others, Delivery.Reliable);
        }

        public static void OnPeerLeft(byte peer)
        {
            if (!Net.IsHost) return;
            if (_dead.TryGetValue(peer, out var d) && d.Paid > 0) RespawnComputer.Failed(peer, d.Paid);
            _dead.Remove(peer);
            RespawnRule.Forget(peer);
            _nextHostCheck = 0f;
            BroadcastRoster();
        }


        public static void TickHost()
        {
            if (!Net.IsHost || _gameOverSent) return;
            float now = Time.unscaledTime;
            if (now < _nextHostCheck) return;
            _nextHostCheck = now + 0.25f;
            if (!DiskReload.Running && !TeamRevivePending) _teamReviveUntil = 0f;

            bool allDead = _dead.ContainsKey(Net.LocalPeer);
            foreach (var p in Net.Peers) if (p.Id != Net.LocalPeer && p.InGame && !_dead.ContainsKey(p.Id)) { allDead = false; break; }
            if (allDead)
            {
                if (now < _teamReviveUntil || DiskReload.Running || Game.World.SessionPause.WaitingCount > 0) return;
                if (_allDeadSince < 0f) _allDeadSince = now;
                else if (now - _allDeadSince >= GameOverConfirmSeconds)
                {
                    if (TryTeamRevive != null && TryTeamRevive()) { _allDeadSince = -1f; return; }
                    _gameOverSent = true;
                    string type = "";
                    foreach (var d in _dead.Values) type = d.Type;
                    Net.Send(new GameOverMsg { Type = type }, Target.All, Delivery.Reliable);
                }
                return;
            }
            _allDeadSince = -1f;

            foreach (var kv in _dead)
            {
                var d = kv.Value;
                if (d.AdminUntil <= 0f || now < d.AdminUntil) continue;
                d.AdminUntil = 0f;
                if (!d.Assigned) continue;
                d.Assigned = false;
                CtLog.Info($"[Players] peer {kv.Key}: forced respawn never arrived, back to the normal respawn rules");
                RespawnComputer.Failed(kv.Key, d.Paid);
                d.Paid = 0;
                BroadcastRoster();
            }

            if (!RespawnButtonMath.AutomaticBreakroomRespawn(CtConfig.EffectiveRespawnMethod)) return;
            foreach (var kv in _dead)
            {
                var d = kv.Value;
                if (d.Assigned) continue;
                if (!RespawnRule.TryAssign(kv.Key, d.Level, d.Local, d.Since, out ushort lvl, out Vector3 local, out float yaw)) continue;
                d.Assigned = true; d.AssignedLevel = lvl;
                var msg = new RespawnAssignMsg { Level = lvl, LocalPos = local, Yaw = yaw };
                if (kv.Key == Net.LocalPeer) ApplyAssignment(msg);
                else Net.Send(in msg, Target.ToPeer(kv.Key), Delivery.Reliable);
                CtLog.Info($"[Players] peer {kv.Key}: respawn breakroom = level {lvl} (died in level {d.Level})");
                BroadcastRoster();
                break;
            }
        }


        public static void RunVanillaGameOver(string type)
        {
            var gm = CL_GameManager.gMan;
            if (gm == null) return;
            if (PlayerAccess.GameManagerDead) return;
            type = (type ?? "").ToLowerInvariant();
            PlayerAccess.GameManagerDead = true;
            try { CL_GameManager._onPlayerDeath?.Invoke(); } catch (Exception e) { CtLog.Warn("[Players] _onPlayerDeath: " + e.Message); }
            try { StatManager.sessionStats.UpdateStatistic("deaths", 1, StatManager.Statistic.DataType.Int, StatManager.Statistic.ModType.Add); } catch { }
            try
            {
                if (gm.deathTypes != null && gm.deathTypes.Count > 0)
                {
                    CL_GameManager.curDeathType = gm.deathTypes[0];
                    foreach (var dt in gm.deathTypes) if (dt != null && dt.name == type) CL_GameManager.curDeathType = dt;
                }
                string text = CL_LocalizationManager.GetLocalization("deathmessages", type);
                if (string.IsNullOrEmpty(text)) text = CL_LocalizationManager.GetLocalization("deathmessages", "basic");
                var screen = gm.statManager != null ? gm.statManager.GetScoreScreen(false) : null;
                if (screen != null) { screen.SetDeathText(text); screen.SetTip(gm.GetReleventTip()); }
            }
            catch (Exception e) { CtLog.Warn("[Players] death text: " + e.Message); }
            if (!PlayerAccess.StartEndGameSequence(gm, false)) CtLog.Error("[Players] could not start EndGameSequence");
            try { gm.localPlayer?.KillEffects(type); } catch { }
        }
    }
}
