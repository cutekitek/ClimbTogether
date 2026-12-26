using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;
using LevelInfo = WorldLoader.LevelInfo;

namespace ClimbTogether.Game.World
{
    internal static class ScriptedUnload
    {
        [ThreadStatic] private static int _depth;
        public static bool Active => _depth > 0;
        private static bool _late;
        public static bool Relaxed => _late || (_depth > 0 && Interact.Doors.InGatedChain);
        public static int Runs, LateRuns;

        private const float TickSeconds = 0.25f;
        private static readonly List<M_Level> _starts = new List<M_Level>();
        private static float _nextTick;

        public static int LodsDropped;

        public static void Enter() { _depth++; Runs++; }
        public static void Exit() { if (_depth > 0) _depth--; }

        public static void Reset() { _starts.Clear(); _nextTick = 0f; }

        public static void Remember(UT_WorldLoaderController controller)
        {
            var level = controller != null ? controller.GetComponentInParent<M_Level>(true) : null;
            if (level != null && !_starts.Contains(level)) _starts.Add(level);
        }

        public static void Tick(WorldLoader wl)
        {
            if (_starts.Count == 0 || Time.unscaledTime < _nextTick) return;
            _nextTick = Time.unscaledTime + TickSeconds;
            if (wl == null || !wl.gameObject.activeInHierarchy || !WorldLoader.isLoaded || WorldAccess.WorldLoaderLoading(wl) || LevelChain.GenRunning > 0 || ReloadSpot.Rebuilding) return;
            var branch = wl.currentBranch;
            if (branch?.levelTracker == null) return;
            for (int i = _starts.Count - 1; i >= 0; i--)
            {
                var info = LevelChain.FindLevelInfo(wl, _starts[i]);
                if (info == null) { _starts.RemoveAt(i); continue; }
                if (info.branch != branch) continue;
                int start = branch.levelTracker.IndexOf(info);
                if (start > 0 && !UnloadBefore(wl, start)) continue;
                _starts.RemoveAt(i);
            }
        }

        private static bool UnloadBefore(WorldLoader wl, int start)
        {
            _late = true;
            try
            {
                if (Streaming.LowestPlayerIndex(wl, wl.currentBranch) < start) return false;
                CtLog.Info($"[World] every player is past the level script's unload: unloading the {start} level(s) before {wl.currentBranch.levelTracker[start].GetLevel().name}");
                WorldAccess.WL_UnloadLevelRange?.Invoke(wl, new object[] { 0, start });
                LateRuns++;
                return true;
            }
            finally { _late = false; }
        }

        private static int StartBehind(WorldLoader.BranchInfo branch)
        {
            for (int i = branch.levelTracker.IndexOf(branch.currentLevel); i > 0; i--)
                if (_starts.Contains(branch.levelTracker[i].GetLevel())) return i;
            return 0;
        }

        public static ushort OwnLevel(ushort located)
        {
            if (_starts.Count == 0 || located == LevelSpace.NoLevel || !LevelChain.TryGetLevel(located, out var level)) return located;
            var wl = WorldLoader.instance;
            var branch = wl != null ? wl.currentBranch : null;
            if (branch?.levelTracker == null || branch.currentLevel == null) return located;
            int index = branch.levelTracker.FindIndex(x => x.GetLevel() == level);
            if (index < 0 || index >= StartBehind(branch)) return located;
            ushort current = LevelChain.NetLevelOf(branch.currentLevel);
            return LevelSpace.TryGetLevel(current, out _) ? current : located;
        }

        public static LevelInfo PreferAhead(WorldLoader wl, Vector3 position, LevelInfo picked)
        {
            var branch = wl != null ? wl.currentBranch : null;
            if (_starts.Count == 0 || branch?.levelTracker == null || branch.currentLevel == null || picked == null || picked.branch != branch) return picked;
            var levels = branch.levelTracker;
            int start = StartBehind(branch);
            if (levels.IndexOf(picked) >= start) return picked;
            for (int i = start; i < levels.Count; i++)
            {
                var level = levels[i].GetLevel();
                if (level != null && level.GetLocalBounds().Contains(level.transform.worldToLocalMatrix.MultiplyPoint3x4(position))) return levels[i];
            }
            return picked;
        }

        public static void DropLodsBehind(WorldLoader wl)
        {
            var b = wl?.currentBranch;
            if (b?.levelTracker == null || b.currentLevel == null) return;
            int cur = b.levelTracker.IndexOf(b.currentLevel);
            for (int i = 0; i < cur; i++)
            {
                var li = b.levelTracker[i];
                if (li?.spawnedLOD == null) continue;
                CtLog.Info($"[World] level script unload: {li.GetLevel()?.name} is kept for a player; dropping its LOD {li.spawnedLOD.name}");
                UnityEngine.Object.Destroy(li.spawnedLOD);
                li.spawnedLOD = null;
                LodsDropped++;
            }
        }
    }

    [HarmonyPatch(typeof(UT_WorldLoaderController), nameof(UT_WorldLoaderController.UnloadPreviousLevels))]
    internal static class Patch_UT_WorldLoaderController_UnloadPreviousLevels
    {
        private static void Prefix(UT_WorldLoaderController __instance, out bool __state)
        {
            __state = Net.Active;
            if (__state) { ScriptedUnload.Enter(); ScriptedUnload.Remember(__instance); CtLog.Info("[World] level script unloads the levels behind the players"); }
        }

        private static Exception Finalizer(bool __state, Exception __exception)
        {
            if (!__state) return __exception;
            ScriptedUnload.Exit();
            try { ScriptedUnload.DropLodsBehind(WorldLoader.instance); }
            catch (Exception e) { CtLog.Warn("[World] dropping LODs behind: " + e.Message); }
            return __exception;
        }
    }

    [HarmonyPatch(typeof(WorldLoader), nameof(WorldLoader.GetClosestLevelToPosition))]
    internal static class Patch_WorldLoader_GetClosestLevelToPosition_ScriptedUnload
    {
        private static void Postfix(Vector3 position, ref LevelInfo __result)
        {
            if (Net.Active) __result = ScriptedUnload.PreferAhead(WorldLoader.instance, position, __result);
        }
    }
}
