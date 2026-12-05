using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    /// <summary>
    /// Co-op death rules.
    /// <list type="bullet">
    /// <item>Local death (ENT_Player.Kill ran; CL_GameManager.Die is suppressed in a session) → DiedMsg to everyone →
    ///   local player spectates a living teammate. Inventory policy: KEEP — Kill already stashed the hand items into the
    ///   bag (vanilla StashItemsInHand(force)); nothing is dropped or cleared, Revive() rescans the inventory.</item>
    /// <item>Host tracks the dead set. Default (<c>[Rules] RespawnMethod = ComputerButtonOnly</c>): nothing is assigned
    ///   automatically; a teammate's computer RESPAWN button (<see cref="RespawnComputer"/>), the host's ct_respawn
    ///   (<see cref="AdminMoves"/>) or a team disk life (TeamRevive) brings the player back. With the two older methods,
    ///   for each dead peer <see cref="RespawnRule"/> picks the breakroom: the next
    ///   <c>M_Level.safeArea</c> level above the death point (<see cref="Breakrooms.TryFindAbove"/>; level ids grow with
    ///   generation order, i.e. upward along the climb, and the spot must be above the death point and the mass). By
    ///   default the peer keeps spectating until a living teammate has reached that breakroom (at least 5 s after the
    ///   death); the instant option assigns it as soon as it is loaded on the host.</item>
    /// <item>RespawnAssign (host → peer): the peer waits until that level is loaded locally, then Revive()s, teleports there
    ///   and sends RespawnedMsg. After 25 s unresolved it falls back to the spectated teammate's position.</item>
    /// <item>When every connected peer is in the host's dead set → GameOverMsg to all → every peer runs the vanilla
    ///   game-over branch of CL_GameManager.Die (death text, tip, EndGameSequence, KillEffects). The vanilla revive
    ///   branch (disk save → ReviveSequence: StopAllEvents + ClearCurrentGenerator + LoadSave) is never run in a session.</item>
    /// </list>
    /// Why the host decides the spot: the level chain and its ids are host-authored, so any loaded level id means the
    /// same level everywhere, but which levels are currently loaded differs per machine (free roaming) — deciding on the
    /// dying peer could pick a breakroom the host already unloaded or skip one it hasn't generated yet.
    /// </summary>
    internal static class DeathFlow
    {
        public const float RespawnFallbackSeconds = 25f;
        public const float GameOverConfirmSeconds = 1.0f;

        private sealed class DeadInfo
        {
            public string Type = "";
            public ushort Level;
            public Vector3 Local;
            public bool Assigned;
            public ushort AssignedLevel;
            public float Since = Time.unscaledTime;
        }

        // host state
        private static readonly Dictionary<byte, DeadInfo> _dead = new Dictionary<byte, DeadInfo>();
        private static float _nextHostCheck;
        private static float _allDeadSince = -1f;
        private static bool _gameOverSent;

        // local state
        private static string _localDeathType = "";
        private static bool _hasPending;
        private static RespawnAssignMsg _pending;
        private static float _pendingSince;
        private static float _deadSince;
        private static bool _gameOverRan;
        private static bool _vanillaDieOnSessionEnd;
        private static string _deferredGameOver; // GameOver arrived during the killcam: run it when the killcam ends

        public static bool LocalDead => Spectator.Active;
        public static bool HasPendingRespawn => _hasPending;

        /// <summary>World position of the assigned breakroom spot (the dead body is parked there so the room streams in).</summary>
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
        /// <summary>Host: seconds since this peer's death (0 when alive).</summary>
        public static float HostDeadSeconds(byte peer) => _dead.TryGetValue(peer, out var d) ? Time.unscaledTime - d.Since : 0f;

        // ================= admin respawn (AdminMoves: ct_respawn / menu button) =================

        private static Func<Vector3?> _forcedSpot;
        private static float _forcedYaw, _forcedSince;

        /// <summary>
        /// Local: respawn the dead local player now at the spot <paramref name="spot"/> returns (null = not ready yet, e.g.
        /// the level is not active here). Same Respawn as a breakroom respawn (Revive keeps the inventory, spectator and
        /// killcam end, RespawnedMsg makes everybody, the host's dead set and the mass chase see the player alive).
        /// </summary>
        /// <summary>Host: an admin respawn was sent to this dead peer; no breakroom assignment meanwhile.</summary>
        internal static void MarkAdminRespawn(byte peer)
        {
            if (_dead.TryGetValue(peer, out var d)) d.Assigned = true;
        }

        internal static bool ForceRespawn(Func<Vector3?> spot, float yaw)
        {
            if (!Spectator.Active || _gameOverRan || spot == null) return false;
            _forcedSpot = spot; _forcedYaw = yaw; _forcedSince = Time.unscaledTime;
            CtLog.Info("[Players] forced respawn requested (admin)");
            return true;
        }

        // ================= group transits (World/GroupTransit: the whole team moved into another branch) =================

        /// <summary>Host, everybody dead: true when a disk life revives the team instead of the game over (TeamRevive).</summary>
        internal static Func<bool> TryTeamRevive;

        /// <summary>
        /// Host: respawn every dead player at <paramref name="level"/> (0: the next breakroom above each one's death,
        /// else that death level) now (team revive from a disk life).
        /// </summary>
        private static float _teamReviveUntil;

        internal static void AssignAllDead(ushort level, Vector3 local, float yaw)
        {
            _teamReviveUntil = Time.unscaledTime + 45f;
            foreach (var kv in new List<KeyValuePair<byte, DeadInfo>>(_dead))
            {
                var d = kv.Value;
                ushort lvl = level; Vector3 loc = local; float y = yaw;
                if (lvl == 0 && !Breakrooms.TryFindAbove(d.Level, d.Local, out lvl, out loc, out y)) { lvl = d.Level; loc = d.Local; y = 0f; }
                d.Assigned = true; d.AssignedLevel = lvl;
                var msg = new RespawnAssignMsg { Level = lvl, LocalPos = loc, Yaw = y };
                if (kv.Key == Net.LocalPeer) ApplyAssignment(msg);
                else Net.Send(in msg, Target.ToPeer(kv.Key), Delivery.Reliable);
                CtLog.Info($"[Players] peer {kv.Key}: team revive, respawn in level {lvl}");
            }
            BroadcastRoster();
        }

        /// <summary>Host: while this returns true no respawn breakroom is assigned (a group transit is in progress).</summary>
        internal static Func<bool> HoldAssignments;

        /// <summary>
        /// Host: the team moved into the branch that <paramref name="inNewBranch"/> recognises. Dead players who died
        /// outside it now count as having died at <paramref name="baseLevel"/> (its first level), so their respawn is
        /// the next breakroom of the new branch; assignments outside it are dropped. Returns the affected peers.
        /// </summary>
        internal static List<byte> RebaseDead(Func<ushort, bool> inNewBranch, ushort baseLevel)
        {
            var changed = new List<byte>();
            foreach (var kv in _dead)
            {
                var d = kv.Value;
                bool moved = false;
                if (!inNewBranch(d.Level)) { d.Level = baseLevel; d.Local = Vector3.zero; moved = true; }
                if (d.Assigned && !inNewBranch(d.AssignedLevel)) { d.Assigned = false; moved = true; }
                if (moved) changed.Add(kv.Key);
            }
            if (changed.Count > 0) BroadcastRoster();
            return changed;
        }

        /// <summary>Local: drop a pending respawn whose breakroom is not accepted (the team left that branch).</summary>
        internal static bool CancelPending(Func<ushort, bool> keep)
        {
            if (!_hasPending || (keep != null && keep(_pending.Level))) return false;
            CtLog.Info($"[Players] pending respawn in level {_pending.Level} cancelled: the team moved to another branch");
            _hasPending = false;
            return true;
        }

        public static void ResetRun()
        {
            _dead.Clear(); _allDeadSince = -1f; _gameOverSent = false; RespawnRule.Clear();
            _hasPending = false; _gameOverRan = false; _localDeathType = ""; _deferredGameOver = null; _forcedSpot = null; _teamReviveUntil = 0f;
        }

        // ================= local player =================

        /// <summary>Called from the ENT_Player.Kill postfix when the local player just died in a session.</summary>
        public static void OnLocalDeath(ENT_Player p, string type, Damageable.DamageInfo killInfo = null)
        {
            if (p == null || Spectator.Active || _gameOverRan) return;
            _localDeathType = type ?? "";
            ushort lvl = LevelSpace.ToLocal(p.transform.position, out var local);
            CtLog.Info($"[Players] local player died ({type}) in level {lvl}; spectating until respawn");
            try { p.KillEffects(type ?? ""); } catch { }
            _hasPending = false;
            _deadSince = Time.unscaledTime;
            Spectator.Begin(p, _localDeathType, killInfo);
            Net.Send(new DiedMsg { Type = _localDeathType, Level = lvl, LocalPos = local }, Target.All, Delivery.Reliable);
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
                // only while the run is still loaded: leaving to the menu tears the gamemode down first, and the
                // vanilla end-of-run sequence (GetGamemodeName) then throws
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
                // Admin respawn (AdminMoves, ct_respawn): skip the killcam, respawn as soon as the spot resolves here.
                if (!Spectator.Active || _gameOverRan) { _forcedSpot = null; return; }
                if (Spectator.InKillcam) Killcam.Finish();
                var fp = ENT_Player.playerObject;
                Vector3? spot = null;
                try { spot = _forcedSpot(); } catch (Exception e) { CtLog.Warn("[Players] forced respawn spot: " + e.Message); }
                if (fp != null && spot.HasValue) { _forcedSpot = null; _hasPending = false; Respawn(fp, spot.Value, _forcedYaw); return; }
                if (Time.unscaledTime - _forcedSince > 15f) { _forcedSpot = null; CtLog.Warn("[Players] forced respawn: the spot never became available here"); }
                return;
            }
            // The killcam plays out first; the body stays on the death spot meanwhile (see Spectator.Update).
            if (!Spectator.Active || !_hasPending || Spectator.InKillcam) return;
            var player = ENT_Player.playerObject;
            if (player == null) return;
            // The breakroom must be streamed in (active colliders) here, or the respawned player falls through it.
            if (LevelSpace.TryGetLevel(_pending.Level, out var levelRoot) && levelRoot.gameObject.activeInHierarchy
                && LevelSpace.TryToWorld(_pending.Level, _pending.LocalPos, out var world))
            {
                // The host may have picked the spot while the room was inactive on its side (no raycasts there);
                // the room is active here now, so pick the exact floor spot locally.
                var ml = levelRoot.GetComponent<M_Level>();
                float yaw = _pending.Yaw;
                if (ml != null) { world = Breakrooms.SpawnPoint(ml, out var anchor); if (anchor != null) yaw = anchor.eulerAngles.y + 180f; }
                Respawn(player, world, yaw);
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
                p.Revive();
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
            LocalPlayerSync.ForceResend();
            ushort lvl = LevelSpace.ToLocal(p.transform.position, out var local);
            CtLog.Info($"[Players] respawned at breakroom (level {lvl})");
            Net.Send(new RespawnedMsg { Level = lvl, LocalPos = local }, Target.All, Delivery.Reliable);
        }

        /// <summary>Scripted deaths call CL_GameManager.Die() directly (ChangeState("die")): turn them into a real kill.</summary>
        public static void OnSuppressedDie(string type)
        {
            var p = ENT_Player.playerObject;
            if (p != null && !p.dead && !Spectator.Active && !_gameOverRan) p.Kill(type ?? "");
        }

        public static void OnSessionEnded()
        {
            if (Spectator.Active)
            {
                Spectator.End();
                _vanillaDieOnSessionEnd = true; // resolved next frame once Net.Active is false
            }
            _hasPending = false; _deferredGameOver = null;
            _dead.Clear(); _gameOverSent = false; _allDeadSince = -1f; RespawnRule.Clear();
        }

        // ================= every peer: replicated state =================

        public static void OnDied(DiedMsg m, MessageContext ctx)
        {
            // Host: a peer that is still loading the host's (re)started run cannot die in it: this death happened in the
            // previous run just before the restart reached it. Taking it would hide that player and never respawn them.
            if (Net.IsHost && !ctx.IsLocal && Net.GetPeer(ctx.Sender) is NetPeerInfo info && !info.InGame)
            {
                CtLog.Info($"[Players] #{ctx.Sender} died ({m.Type}) while loading the new run: ignored (previous run)");
                return;
            }
            var e = PlayerRegistry.Get(ctx.Sender);
            if (e != null) e.Alive = false;
            if (!ctx.IsLocal) CtLog.Info($"[Players] {e?.Name ?? ("#" + ctx.Sender)} died ({m.Type})");
            if (!Net.IsHost) return;
            _dead[ctx.Sender] = new DeadInfo { Type = m.Type ?? "", Level = m.Level, Local = m.LocalPos };
            _nextHostCheck = 0f;
            BroadcastRoster();
        }

        public static void OnRespawned(RespawnedMsg m, MessageContext ctx)
        {
            var e = PlayerRegistry.Get(ctx.Sender);
            if (e != null) e.Alive = true;
            if (!Net.IsHost) return;
            _dead.Remove(ctx.Sender);
            RespawnRule.Forget(ctx.Sender);
            _allDeadSince = -1f;
            _teamReviveUntil = 0f;
            BroadcastRoster();
        }

        public static void OnGameOver(GameOverMsg m, MessageContext ctx)
        {
            if (!ctx.FromHost || _gameOverRan) return;
            _gameOverRan = true;
            _hasPending = false;
            string type = string.IsNullOrEmpty(m.Type) ? _localDeathType : m.Type;
            CtLog.Info("[Players] all players are dead: game over");
            if (Spectator.InKillcam) { _deferredGameOver = type ?? ""; return; } // let the last death's killcam finish (TickLocal)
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
                if (r.Peer == Net.LocalPeer) continue; // our own state is ours
                var rp = RemotePlayers.GetOrAdd(r.Peer);
                if (rp == null) continue;
                var e = PlayerRegistry.Get(r.Peer);
                if (e != null) e.Alive = r.Alive;
            }
        }

        public static List<RosterEntry> BuildRoster()
        {
            var list = new List<RosterEntry>();
            foreach (var p in Net.Peers)
            {
                if (list.Count >= NetConst.MaxPlayers) break;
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
            _dead.Remove(peer);
            RespawnRule.Forget(peer);
            _nextHostCheck = 0f;
            BroadcastRoster();
        }

        // ================= host =================

        public static void TickHost()
        {
            if (!Net.IsHost || _gameOverSent) return;
            float now = Time.unscaledTime;
            if (now < _nextHostCheck) return;
            _nextHostCheck = now + 0.25f;

            // Game over: every connected peer is dead.
            var peers = Net.Peers;
            bool allDead = peers.Count > 0 && _dead.ContainsKey(Net.LocalPeer); // host itself must be dead too
            foreach (var p in peers) if (!_dead.ContainsKey(p.Id)) { allDead = false; break; }
            if (allDead)
            {
                if (now < _teamReviveUntil) return; // a team revive is on its way: nobody has respawned yet
                if (_allDeadSince < 0f) _allDeadSince = now;
                else if (now - _allDeadSince >= GameOverConfirmSeconds)
                {
                    // a vanilla disk save ("life") revives the team instead (Players/TeamRevive.cs)
                    if (TryTeamRevive != null && TryTeamRevive()) { _allDeadSince = -1f; return; }
                    _gameOverSent = true;
                    string type = "";
                    foreach (var d in _dead.Values) type = d.Type; // last one wins (any is fine for the death text)
                    Net.Send(new GameOverMsg { Type = type }, Target.All, Delivery.Reliable);
                }
                return;
            }
            _allDeadSince = -1f;

            // Automatic respawn assignment: off with the default method (ComputerButtonOnly): dead players come back only
            // from a computer's RESPAWN button (RespawnComputer), the host's ct_respawn (AdminMoves) or a team disk life.
            if (!RespawnButtonMath.AutomaticBreakroomRespawn(CtConfig.EffectiveRespawnMethod)) return;
            if (HoldAssignments != null && HoldAssignments()) return;
            foreach (var kv in _dead)
            {
                var d = kv.Value;
                if (d.Assigned) continue;
                // Rule (RespawnRule): the next breakroom above the death point, once a living teammate has reached it
                // (default) or as soon as it exists (instant option).
                if (!RespawnRule.TryAssign(kv.Key, d.Level, d.Local, d.Since, out ushort lvl, out Vector3 local, out float yaw)) continue;
                d.Assigned = true; d.AssignedLevel = lvl;
                var msg = new RespawnAssignMsg { Level = lvl, LocalPos = local, Yaw = yaw };
                if (kv.Key == Net.LocalPeer) ApplyAssignment(msg);
                else Net.Send(in msg, Target.ToPeer(kv.Key), Delivery.Reliable);
                CtLog.Info($"[Players] peer {kv.Key}: respawn breakroom = level {lvl} (died in level {d.Level})");
                BroadcastRoster();
                break; // one per tick keeps the dictionary iteration safe (BroadcastRoster doesn't mutate it, but be conservative)
            }
        }

        // ================= vanilla game over =================

        /// <summary>
        /// The non-revive branch of CL_GameManager.Die (verified body): dead=true, _onPlayerDeath, "deaths" stat,
        /// death text + tip on the score screen, EndGameSequence(false), localPlayer.KillEffects(type).
        /// </summary>
        public static void RunVanillaGameOver(string type)
        {
            var gm = CL_GameManager.gMan;
            if (gm == null) return;
            if (GameAccess.GameManagerDead) return;
            type = (type ?? "").ToLowerInvariant();
            GameAccess.GameManagerDead = true;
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
            if (!GameAccess.StartEndGameSequence(gm, false)) CtLog.Error("[Players] could not start EndGameSequence");
            try { gm.localPlayer?.KillEffects(type); } catch { }
        }
    }
}
