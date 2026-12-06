using System;
using ClimbTogether.Networking;
using HarmonyLib;

namespace ClimbTogether.Game.World
{
    internal static class ScriptedUnload
    {
        [ThreadStatic] private static int _depth;
        public static bool Active => _depth > 0;
        public static bool Relaxed => _depth > 0 && Interact.Doors.InGatedChain;
        public static int Runs;

        public static int LodsDropped;

        public static void Enter() { _depth++; Runs++; }
        public static void Exit() { if (_depth > 0) _depth--; }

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
        private static void Prefix(out bool __state)
        {
            __state = Net.Active;
            if (__state) { ScriptedUnload.Enter(); CtLog.Info("[World] level script unloads the levels behind the players"); }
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
}
