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
    internal static class Streaming
    {
        public const int KeepBelow = 3;
        public const float NearLevel = 60f;
        public const double PinStaleSeconds = 15.0;

        private static readonly HashSet<LevelInfo> _keep = new HashSet<LevelInfo>();
        private static readonly Dictionary<M_Level, LevelInfo> _infoByLevel = new Dictionary<M_Level, LevelInfo>();
        private static int _keepFrame = -1, _mapsFrame = -1;
        public static int KeepCount => _keep.Count;

        public static LevelInfo LevelInfoOf(NetPlayer p) => LevelInfoOf(p, float.PositiveInfinity);

        public static LevelInfo LevelInfoOf(NetPlayer p, float maxDist)
        {
            if (p == null) return null;
            M_Level lvl = null;
            if (p.Level != LevelSpace.NoLevel) LevelChain.TryGetLevel(p.Level, out lvl);
            if (lvl == null)
            {
                ushort id = float.IsPositiveInfinity(maxDist) ? LevelChain.Locate(p.Position) : LevelChain.LocateNear(p.Position, maxDist);
                if (id != LevelSpace.NoLevel) LevelChain.TryGetLevel(id, out lvl);
            }
            return LevelInfoOf(lvl);
        }

        public static LevelInfo LevelInfoOf(M_Level lvl) => lvl != null && _infoByLevel.TryGetValue(lvl, out var li) ? li : null;

        internal static void RebuildMaps(WorldLoader wl)
        {
            if (_mapsFrame == Time.frameCount) return;
            _mapsFrame = Time.frameCount;
            _infoByLevel.Clear();
            if (wl == null) return;
            var list = WorldAccess.WL_branches != null ? WorldAccess.WL_branches(wl) : null;
            bool sawCurrent = false;
            if (list != null)
                for (int i = 0; i < list.Count; i++)
                {
                    var b = list[i];
                    if (b == null) continue;
                    if (b == wl.currentBranch) sawCurrent = true;
                    AddBranch(b);
                }
            if (!sawCurrent && wl.currentBranch != null) AddBranch(wl.currentBranch);
        }

        private static void AddBranch(BranchInfo b)
        {
            var t = b.levelTracker;
            if (t == null) return;
            for (int i = 0; i < t.Count; i++)
            {
                var li = t[i];
                var l = li?.GetLevel();
                if (l != null) _infoByLevel[l] = li;
            }
        }

        public static void RebuildKeepSet(WorldLoader wl)
        {
            if (_keepFrame == Time.frameCount) return;
            _keepFrame = Time.frameCount;
            _keep.Clear();
            RebuildMaps(wl);
            if (ReloadSpot.Rebuilding) return;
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
                if (ScriptedUnload.Relaxed && !p.Alive) continue;
                if (!InWorld(p)) continue;
                var li = LevelInfoOf(p, NearLevel);
                for (int depth = 0; li != null && li.branch != branch && depth < 16; depth++) li = li.branch?.parentLevel;
                if (li == null || li.branch != branch) continue;
                int idx = branch.levelTracker.IndexOf(li);
                if (idx >= 0 && (min < 0 || idx < min)) min = idx;
            }
            return min;
        }

        private static bool InWorld(NetPlayer p)
        {
            if (!Game.Players.RemotePlayers.All.TryGetValue(p.Peer, out var rp) || rp == null) return false;
            return rp.HasState && rp.LastPoseTime > 0 && Net.Time - rp.LastPoseTime <= PinStaleSeconds;
        }

        public static void HostContinueForRemotes(WorldLoader wl)
        {
            if (!Net.IsHost || wl == null || !WorldLoader.isLoaded || WorldAccess.WorldLoaderLoading(wl) || LevelChain.GenRunning > 0 || ReloadSpot.Rebuilding) return;
            RebuildMaps(wl);
            var all = PlayerRegistry.All;
            for (int i = 0; i < all.Count; i++)
            {
                var p = all[i];
                if (p == null || p.IsLocal || !p.Alive) continue;
                var li = LevelInfoOf(p);
                var br = li?.branch;
                if (br?.levelTracker == null || br.levelTracker.Count == 0) continue;
                var last = br.levelTracker[br.levelTracker.Count - 1];
                var lvl = last.GetLevel();
                if (li != last || lvl == null || last.stopLevel || lvl.IsPausingGeneration()) continue;
                var gp = new GenerationParameters { lastRegion = lvl.region };
                wl.seed++;
                CtLog.Info($"[World] continuing generation for remote player {p.Peer} (last region {gp.lastRegion})");
                if (br == wl.currentBranch) { try { wl.UnloadPreviousLevels(5); } catch (Exception e) { CtLog.Error("[World] UnloadPreviousLevels", e); } }
                var it = WorldAccess.GenerateLevels(wl, br, gp);
                if (it != null) wl.StartCoroutine(it);
                return;
            }
        }

        private static readonly HashSet<LevelInfo> _foreignActive = new HashSet<LevelInfo>();
        private static readonly List<LevelInfo> _tmp = new List<LevelInfo>();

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
                    lvl.CycleColliders();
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

        public static void Reset() { _keep.Clear(); _infoByLevel.Clear(); _foreignActive.Clear(); _keepFrame = -1; _mapsFrame = -1; }
    }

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
            __0.adjacent = false;
            if (!was)
            {
                lvl.OnLevelActivate();
                WorldLoader.onLevelActivate?.Invoke(__0);
                lvl.CycleColliders();
            }
            __result = true;
            return false;
        }
    }

    [HarmonyPatch(typeof(WorldLoader), "UnloadLevelRange")]
    internal static class Patch_WorldLoader_UnloadLevelRange
    {
        private static bool Prefix(WorldLoader __instance, int start, ref int end)
        {
            if (!Net.Active || start != 0) return true;
            int low = Streaming.LowestPlayerIndex(__instance, __instance.currentBranch);
            if (low < 0) return true;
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
