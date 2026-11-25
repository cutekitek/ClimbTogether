using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Events
{
    /// <summary>
    /// Host side of session events.
    /// <para><b>Who rolls:</b> only the host runs CL_EventManager.CheckEventList. Level-entry rolls happen when ANY player
    /// enters a level instance that no player has entered before in this run (the host's own M_Level.OnEnter through the
    /// vanilla EnterLevel, remote players by polling PlayerRegistry.Level). This keeps the single-player event frequency
    /// (one roll per level instance) instead of multiplying it by the player count. Re-entering an already visited level
    /// does not re-roll. The once-per-second rolls run for the host's context (vanilla Update) and additionally for every
    /// distinct (region, subregion) a living remote player is in, skipping events already rolled for the host.</para>
    /// <para>A remote roll temporarily switches CL_EventManager.currentLevel/Region/Subregion to the remote player's level
    /// so GetPossibleEvents / start context are those of that player, then restores the host's values.</para>
    /// </summary>
    internal static class EventsHost
    {
        /// <summary>Peer whose context is being rolled (recorded as the event's trigger player).</summary>
        internal static byte ContextPeer = NetConst.HostPeer;
        internal static int InStopAll;
        /// <summary>Ids currently inside SessionEvent.StopEvent on the host (RemoveEvent then reports ViaStopEvent).</summary>
        internal static readonly HashSet<string> Stopping = new HashSet<string>();
        private static readonly HashSet<M_Level> _visited = new HashSet<M_Level>();

        private sealed class RemoteCtx { public ushort LevelId = ushort.MaxValue; public M_Level Level; public M_Region Region; public M_Subregion Sub; }
        private static readonly Dictionary<byte, RemoteCtx> _remote = new Dictionary<byte, RemoteCtx>();
        private static float _secondTimer = 1f;

        // Locator ledger for join-in-progress (latest state set by event modules on the host).
        internal static readonly Dictionary<NetId, bool> LocatorLedger = new Dictionary<NetId, bool>();
        internal static readonly Dictionary<string, bool> LocatorGroupLedger = new Dictionary<string, bool>();

        internal static void ResetRunState()
        {
            _visited.Clear();
            _remote.Clear();
            Stopping.Clear();
            InStopAll = 0;
            ContextPeer = NetConst.HostPeer;
            LocatorLedger.Clear();
            LocatorGroupLedger.Clear();
        }

        internal static void ForgetPeer(byte peer) => _remote.Remove(peer);

        /// <summary>True if no player entered <paramref name="level"/> before (marks it visited).</summary>
        internal static bool MarkVisited(M_Level level) => level == null || _visited.Add(level);

        // ---------------------------------------------------------------- broadcasts
        internal static void BroadcastStart(SessionEvent clone, M_Level curLevel)
        {
            var info = new EventsRuntime.LiveInfo
            {
                Id = clone.id, Asset = EventsRuntime.CleanName(clone.name), StartTime = Net.Time,
                Level = EventsRuntime.LevelIdOf(curLevel), TriggerPeer = ContextPeer,
            };
            if (info.Id != null) EventsRuntime.Live[info.Id] = info;
            Net.Send(new EvStartedMsg { Id = info.Id, Asset = info.Asset, Level = info.Level, TriggerPeer = info.TriggerPeer }, Target.Others);
            CtLog.Debug($"Events: host started '{info.Id}' (trigger peer {info.TriggerPeer}, level {info.Level})");
        }

        internal static void BroadcastStop(string id)
        {
            EventsRuntime.Live.Remove(id);
            if (InStopAll > 0) return; // one StopAll message covers it
            Net.Send(new EvStoppedMsg { Id = id, ViaStopEvent = Stopping.Contains(id) }, Target.Others);
            CtLog.Debug("Events: host stopped '" + id + "'");
        }

        internal static void BroadcastStopAll()
        {
            EventsRuntime.Live.Clear();
            Net.Send(new EvStopAllMsg(), Target.Others);
        }

        internal static void BroadcastModulesTriggered(SessionEventModule module)
        {
            var se = EventsRuntime.EventOf(module);
            if (se == null || se.modules == null) return;
            int idx = se.modules.IndexOf(module);
            if (idx < 0 || idx > ushort.MaxValue)
            {
                CtLog.Debug($"Events: trigger module {module.GetType().Name} of '{se.id}' is not top-level; clients will not mirror it");
                return;
            }
            Net.Send(new EvModulesTriggeredMsg { Id = se.id, ModuleIndex = (ushort)idx }, Target.Others);
        }

        // ---------------------------------------------------------------- trigger player of an event
        /// <summary>World position of the player whose context started <paramref name="se"/> (host player as fallback).</summary>
        internal static Vector3 TriggerPlayerPosition(SessionEvent se)
        {
            if (se != null && se.id != null && EventsRuntime.Live.TryGetValue(se.id, out var info) && info.TriggerPeer != Net.LocalPeer)
            {
                var p = PlayerRegistry.Get(info.TriggerPeer);
                if (p != null && p.Alive && p.TargetObject != null) return p.Position;
            }
            return ENT_Player.playerObject != null ? ENT_Player.playerObject.transform.position : Vector3.zero;
        }

        // ---------------------------------------------------------------- "any player" area checks
        /// <summary>
        /// mode 0 = region, 1 = subregion, 2 = level (same order as StopEventAfterExit.ExitEvent / AddModuleAfterTrigger.TriggerEvent).
        /// Returns true if at least one living player is still inside the event's start area, false if none is,
        /// null if no player's level is known (caller falls back to vanilla).
        /// </summary>
        internal static bool? AnyPlayerInStartArea(SessionEvent se, int mode)
        {
            bool any = false;
            var local = PlayerRegistry.Local;
            if (local == null || local.Alive)
            {
                var lvl = CL_EventManager.currentLevel;
                if (lvl != null) { any = true; if (InArea(se, lvl, mode)) return true; }
            }
            foreach (var kv in _remote)
            {
                var p = PlayerRegistry.Get(kv.Key);
                if (p == null || !p.Alive || kv.Value.Level == null) continue;
                any = true;
                if (InArea(se, kv.Value.Level, mode)) return true;
            }
            return any ? false : (bool?)null;
        }

        private static bool InArea(SessionEvent se, M_Level lvl, int mode)
        {
            switch (mode)
            {
                case 0:
                    {
                        var start = EventsRuntime.StartRegion?.Invoke(se);
                        if (start == null || lvl.region == null) return true;
                        return lvl.region == start || lvl.region.regionName == start.regionName;
                    }
                case 1:
                    {
                        var start = EventsRuntime.StartSubregion?.Invoke(se);
                        if (lvl.subRegion == null) return true;
                        return start != null && (lvl.subRegion == start || lvl.subRegion.subregionName == start.subregionName);
                    }
                default:
                    return lvl == EventsRuntime.StartLevel?.Invoke(se);
            }
        }

        // ---------------------------------------------------------------- per-frame host work
        internal static void Tick(float dt)
        {
            if (!Net.IsHost || !EventsRuntime.GameReady) return;

            var players = PlayerRegistry.All;
            for (int i = 0; i < players.Count; i++)
            {
                var p = players[i];
                if (p.IsLocal || p.Peer == Net.LocalPeer) continue;
                if (!_remote.TryGetValue(p.Peer, out var ctx)) _remote[p.Peer] = ctx = new RemoteCtx();
                if (p.Level == ctx.LevelId) continue;
                ctx.LevelId = p.Level;
                var lvl = EventsRuntime.LevelFromId(p.Level);
                if (lvl == null || lvl == ctx.Level) continue;
                bool enteredRegion = ctx.Region != lvl.region;
                bool enteredSub = ctx.Sub != lvl.subRegion;
                ctx.Level = lvl; ctx.Region = lvl.region; ctx.Sub = lvl.subRegion;
                if (p.Alive && MarkVisited(lvl))
                    RollInContext(p.Peer, lvl, true, enteredRegion, enteredSub, false, null);
            }

            _secondTimer -= dt;
            if (_secondTimer > 0f) return;
            _secondTimer = 1f;
            RollEverySecondForRemotes();
        }

        private static void RollEverySecondForRemotes()
        {
            if (_remote.Count == 0) return;
            List<SessionEvent> hostList;
            try { hostList = CL_EventManager.GetPossibleEvents(false, false, false, true); }
            catch (Exception e) { CtLog.Debug("Events: GetPossibleEvents failed: " + e.Message); return; }
            var exclude = new HashSet<string>();
            if (hostList != null) foreach (var e in hostList) if (e != null && e.id != null) exclude.Add(e.id);

            var done = new HashSet<(M_Region, M_Subregion)> { (CL_EventManager.currentRegion, CL_EventManager.currentSubregion) };
            foreach (var kv in _remote)
            {
                var ctx = kv.Value;
                var p = PlayerRegistry.Get(kv.Key);
                if (ctx.Level == null || p == null || !p.Alive) continue;
                if (!done.Add((ctx.Region, ctx.Sub))) continue;
                var rolled = RollInContext(kv.Key, ctx.Level, false, false, false, true, exclude);
                if (rolled != null) foreach (var e in rolled) if (e != null && e.id != null) exclude.Add(e.id);
            }
        }

        /// <summary>Runs GetPossibleEvents + CheckEventList as if <paramref name="peer"/>'s level were the current one. Returns the candidates.</summary>
        internal static List<SessionEvent> RollInContext(byte peer, M_Level lvl, bool enteredLevel, bool enteredRegion, bool enteredSub, bool update, HashSet<string> exclude)
        {
            var sL = CL_EventManager.currentLevel; var sR = CL_EventManager.currentRegion; var sS = CL_EventManager.currentSubregion;
            byte prevPeer = ContextPeer;
            try
            {
                CL_EventManager.currentLevel = lvl;
                CL_EventManager.currentRegion = lvl.region;
                CL_EventManager.currentSubregion = lvl.subRegion;
                ContextPeer = peer;
                var list = CL_EventManager.GetPossibleEvents(enteredLevel, enteredRegion, enteredSub, update);
                if (list == null) return null;
                if (exclude != null) list.RemoveAll(e => e == null || exclude.Contains(e.id));
                if (list.Count > 0) CL_EventManager.CheckEventList(list);
                return list;
            }
            catch (Exception e) { CtLog.Error("Events: remote roll for peer " + peer, e); return null; }
            finally
            {
                CL_EventManager.currentLevel = sL; CL_EventManager.currentRegion = sR; CL_EventManager.currentSubregion = sS;
                ContextPeer = prevPeer;
            }
        }

        // ---------------------------------------------------------------- client requests
        internal static void OnStartRequest(EvStartRequestMsg m, MessageContext ctx)
        {
            if (!Net.IsHost || ctx.Sender == NetConst.HostPeer || !EventsRuntime.GameReady) return;
            var asset = EventsRuntime.FindAsset(m.Id, m.Asset);
            if (asset == null) { CtLog.Debug($"Events: peer {ctx.Sender} requested unknown event '{m.Id}'"); return; }
            if (EventsRuntime.IsLive(asset.id)) return;
            var prev = EventsRuntime.PreviousDict;
            if (asset.playOnce && prev != null && prev.ContainsKey(asset.id)) return;
            byte prevPeer = ContextPeer;
            ContextPeer = ctx.Sender;
            try { CL_EventManager.StartEvent(asset); }
            catch (Exception e) { CtLog.Error($"Events: starting '{asset.id}' for peer {ctx.Sender}", e); }
            finally { ContextPeer = prevPeer; }
        }
    }
}
