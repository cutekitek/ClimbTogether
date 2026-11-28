using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;
using BranchInfo = WorldLoader.BranchInfo;
using LevelInfo = WorldLoader.LevelInfo;
using GenerationParameters = WorldLoader.GenerationParameters;

namespace ClimbTogether.Game.World
{
    /// <summary>
    /// Free-roaming streaming. Vanilla WorldLoader keeps only the local player's level (+neighbours) active, destroys
    /// levels 5-10 below it and generates more when the local player reaches the last level. In a session:
    /// <list type="bullet">
    /// <item>levels around EVERY PlayerRegistry entry (dead/spectating included) stay active on every machine;</item>
    /// <item>destructive unloads never go above (lowest player's level index − <see cref="KeepBelow"/>);</item>
    /// <item>the host also continues generation when ANY player reaches the last level; clients never generate.</item>
    /// </list>
    /// The local player's "current level" (OnEnter/OnExit, region intro text, rich presence) stays purely local.
    /// </summary>
    internal static class Streaming
    {
        public const int KeepBelow = 3;

        private static readonly HashSet<LevelInfo> _keep = new HashSet<LevelInfo>();
        private static readonly Dictionary<M_Level, LevelInfo> _infoByLevel = new Dictionary<M_Level, LevelInfo>();
        private static int _keepFrame = -1;
        public static int KeepCount => _keep.Count;

        /// <summary>LevelInfo the player is in (by replicated level id, else by position). Null if unknown.</summary>
        public static LevelInfo LevelInfoOf(NetPlayer p)
        {
            if (p == null) return null;
            M_Level lvl = null;
            if (p.Level != LevelSpace.NoLevel) LevelChain.TryGetLevel(p.Level, out lvl);
            if (lvl == null)
            {
                ushort id = LevelChain.Locate(p.Position);
                if (id != LevelSpace.NoLevel) LevelChain.TryGetLevel(id, out lvl);
            }
            return lvl != null && _infoByLevel.TryGetValue(lvl, out var li) ? li : null;
        }

        private static void RebuildMaps(WorldLoader wl)
        {
            _infoByLevel.Clear();
            foreach (var li in LevelChain.AllLevelInfos(wl))
            {
                var l = li.GetLevel();
                if (l != null) _infoByLevel[l] = li;
            }
        }

        /// <summary>Levels that must stay active for remote players. Rebuilt once per frame.</summary>
        public static void RebuildKeepSet(WorldLoader wl)
        {
            if (_keepFrame == Time.frameCount) return;
            _keepFrame = Time.frameCount;
            _keep.Clear();
            RebuildMaps(wl);
            var all = PlayerRegistry.All;
            for (int i = 0; i < all.Count; i++)
            {
                var p = all[i];
                if (p == null || p.IsLocal) continue;
                var li = LevelInfoOf(p);
                if (li == null) continue;
                _keep.Add(li);
                if (li.connectedLevels == null) continue;
                foreach (var c in li.connectedLevels)
                {
                    if (c == null) continue;
                    _keep.Add(c);
                    var cl = c.GetLevel();
                    if (cl != null && cl.loadAdjacent && c.connectedLevels != null)
                        foreach (var cc in c.connectedLevels) if (cc != null) _keep.Add(cc);
                }
            }
        }

        public static bool Keep(LevelInfo li) => _keep.Contains(li);

        /// <summary>Lowest tracker index (in <paramref name="branch"/>) occupied by any player, -1 if unknown.</summary>
        public static int LowestPlayerIndex(WorldLoader wl, BranchInfo branch)
        {
            if (branch?.levelTracker == null) return -1;
            RebuildMaps(wl);
            int min = branch.currentLevel != null ? branch.levelTracker.IndexOf(branch.currentLevel) : -1;
            var all = PlayerRegistry.All;
            for (int i = 0; i < all.Count; i++)
            {
                var p = all[i];
                if (p == null || p.IsLocal) continue;
                if (ScriptedUnload.Relaxed && !p.Alive) continue;   // gated script: dead players are ignored, as by the gate
                var li = LevelInfoOf(p);
                if (li == null || li.branch != branch) continue;
                int idx = branch.levelTracker.IndexOf(li);
                if (idx >= 0 && (min < 0 || idx < min)) min = idx;
            }
            return min;
        }

        /// <summary>Host: continue generation when a REMOTE player stands in the last level (the local case is vanilla).</summary>
        public static void HostContinueForRemotes(WorldLoader wl)
        {
            if (!Net.IsHost || wl == null || !WorldLoader.isLoaded || GameAccess.WorldLoaderLoading(wl) || LevelChain.GenRunning > 0) return;
            RebuildMaps(wl);
            var all = PlayerRegistry.All;
            for (int i = 0; i < all.Count; i++)
            {
                var p = all[i];
                if (p == null || p.IsLocal) continue;
                var li = LevelInfoOf(p);
                var br = li?.branch;
                if (br?.levelTracker == null || br.levelTracker.Count == 0) continue;
                var last = br.levelTracker[br.levelTracker.Count - 1];
                var lvl = last.GetLevel();
                if (li != last || lvl == null || last.stopLevel || lvl.IsPausingGeneration()) continue;
                // Mirrors the vanilla continuation branch of WorldLoader.LoadUnload/CheckLevelLoad (minus the floating
                // origin recentre, which every machine does for its own local player, see WorldModule).
                var gp = new GenerationParameters { lastRegion = lvl.region };
                wl.seed++;
                CtLog.Info($"[World] continuing generation for remote player {p.Peer} (last region {gp.lastRegion})");
                try { wl.UnloadPreviousLevels(5); } catch (Exception e) { CtLog.Error("[World] UnloadPreviousLevels", e); }
                var it = GameAccess.GenerateLevels(wl, br, gp);
                if (it != null) wl.StartCoroutine(it);
                return; // one batch at a time
            }
        }

        private static readonly HashSet<LevelInfo> _foreignActive = new HashSet<LevelInfo>();
        private static readonly List<LevelInfo> _tmp = new List<LevelInfo>();

        /// <summary>
        /// LoadUnload only walks the current branch of this machine. Levels of OTHER branches (a teammate took a side
        /// branch, or this player did and teammates stayed on the main path) that are in the keep set are activated
        /// here, and deactivated again when nobody is around them any more.
        /// </summary>
        public static void KeepForeignBranches(WorldLoader wl)
        {
            var cur = wl?.currentBranch;
            if (cur == null) return;
            foreach (var li in _keep)
            {
                if (li == null || li.branch == cur || li == cur.parentLevel) continue;
                var lvl = li.GetLevel();
                if (lvl == null) continue;
                bool was = li.loaded && lvl.gameObject.activeSelf;
                if (!lvl.gameObject.activeSelf) lvl.gameObject.SetActive(true);
                li.loaded = true;
                li.adjacent = false;
                if (!was)
                {
                    lvl.OnLevelActivate();
                    WorldLoader.onLevelActivate?.Invoke(li);
                }
                _foreignActive.Add(li);
            }
            _tmp.Clear();
            foreach (var li in _foreignActive) if (li == null || !_keep.Contains(li) || li.branch == cur) _tmp.Add(li);
            foreach (var li in _tmp)
            {
                _foreignActive.Remove(li);
                if (li == null || li.branch == cur || li == cur.parentLevel) continue;
                var lvl = li.GetLevel();
                if (lvl != null && lvl.gameObject.activeSelf) lvl.gameObject.SetActive(false);
                li.loaded = false;
            }
        }

        public static void Reset() { _keep.Clear(); _infoByLevel.Clear(); _foreignActive.Clear(); _keepFrame = -1; }
    }

    /// <summary>
    /// LoadUnload prefix: (1) rebuild the remote keep set; (2) clients: mark the last level as a stop level for the
    /// duration of the call so the vanilla "continue generation" branch (seed++, GenerateLevels) can never run on a
    /// client. The original stopLevel value is restored in the finalizer.
    /// </summary>
    [CriticalPatch]
    [HarmonyPatch(typeof(WorldLoader), "LoadUnload")]
    internal static class Patch_WorldLoader_LoadUnload
    {
        internal struct State { public LevelInfo Last; public bool Orig; }

        private static void Prefix(WorldLoader __instance, out State __state)
        {
            __state = default;
            if (!Net.Active) return;
            try { Streaming.RebuildKeepSet(__instance); } catch (Exception e) { CtLog.Debug("[World] keep set: " + e.Message); }
            if (!Net.IsClient) return;
            var t = __instance.currentBranch?.levelTracker;
            if (t == null || t.Count == 0) return;
            var last = t[t.Count - 1];
            __state = new State { Last = last, Orig = last.stopLevel };
            last.stopLevel = true;
        }

        private static void Postfix(WorldLoader __instance)
        {
            if (!Net.Active) return;
            try { Streaming.KeepForeignBranches(__instance); } catch (Exception e) { CtLog.Debug("[World] foreign branches: " + e.Message); }
        }

        private static void Finalizer(State __state)
        {
            if (__state.Last != null) __state.Last.stopLevel = __state.Orig;
        }
    }

    /// <summary>
    /// The local function CheckLevelLoad (compiler-generated name, resolved dynamically): a level in the remote keep
    /// set is kept active instead of being deactivated. Its OnEnter is NOT run (that is the local player's concern).
    /// </summary>
    [HarmonyPatch]
    internal static class Patch_WorldLoader_CheckLevelLoad
    {
        private static MethodBase TargetMethod()
        {
            var m = AccessTools.GetDeclaredMethods(typeof(WorldLoader))
                .FirstOrDefault(x => x.Name.Contains("CheckLevelLoad") && x.ReturnType == typeof(bool) && x.GetParameters().Length >= 5);
            if (m == null) CtLog.Warn("[World] CheckLevelLoad not found: remote players' levels will not be kept active");
            return m;
        }

        private static bool Prefix(LevelInfo __0, LevelInfo __1, ref bool __result)
        {
            if (!Net.Active || __0 == null || __0 == __1 || !Streaming.Keep(__0)) return true;
            var lvl = __0.GetLevel();
            if (lvl == null) return true;
            bool was = __0.loaded;
            if (!lvl.gameObject.activeSelf) lvl.gameObject.SetActive(true);
            __0.loaded = true;
            __0.adjacent = false; // do not let loadAdjacent chains grow around remote players
            if (!was)
            {
                lvl.OnLevelActivate();
                WorldLoader.onLevelActivate?.Invoke(__0);
            }
            __result = true;
            return false;
        }
    }

    /// <summary>Destructive unloads stop <see cref="Streaming.KeepBelow"/> levels below the lowest player.</summary>
    [HarmonyPatch(typeof(WorldLoader), "UnloadLevelRange")]
    internal static class Patch_WorldLoader_UnloadLevelRange
    {
        private static bool Prefix(WorldLoader __instance, int start, ref int end)
        {
            if (!Net.Active || start != 0) return true;
            int low = Streaming.LowestPlayerIndex(__instance, __instance.currentBranch);
            if (low < 0) return true;
            // a gated level script (ScriptedUnload) may drop everything below the lowest player, as vanilla does
            int limit = low - (ScriptedUnload.Relaxed ? 0 : Streaming.KeepBelow);
            if (limit < end)
            {
                CtLog.Debug($"[World] unload clamped {end} -> {limit} (lowest player at index {low})");
                end = limit;
            }
            return end > start;
        }
    }
}
