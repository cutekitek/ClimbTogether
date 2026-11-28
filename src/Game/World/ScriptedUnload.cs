using System;
using ClimbTogether.Networking;
using HarmonyLib;

namespace ClimbTogether.Game.World
{
    /// <summary>
    /// Level scripts that drop the levels behind the players (UT_WorldLoaderController.UnloadPreviousLevels, wired to
    /// break-room / segment triggers such as the Endless Abyss break room "New Trigger", "Trigger - Load Next Segment",
    /// the Abyss intro "Level Unloader").
    /// <para>Vanilla destroys every level before the current one there (offset 0), LODs included. In a session the
    /// streaming clamp kept <see cref="Streaming.KeepBelow"/> levels below the lowest player. In the Endless Abyss those
    /// kept levels include the round's outro, whose LOD (M4_Abyss_NestOutro_01_LOD: the giant nest) is shown again by
    /// the vanilla LOD pass as soon as the players move on and the outro is no longer loaded, so the nest stayed in the
    /// sky for the whole next round on every machine.</para>
    /// <para>Now: (1) when the unload runs inside a gated zone chain (the break room trigger also closes its door, so it
    /// fires only once every living player has passed), the clamp keeps only the levels living players stand in, like
    /// vanilla; an ungated script keeps the safety margin. (2) After any scripted unload, a level below the current one
    /// that is still kept loses its LOD stand-in, so no LOD of the old path can reappear behind the players.</para>
    /// </summary>
    internal static class ScriptedUnload
    {
        [ThreadStatic] private static int _depth;
        public static bool Active => _depth > 0;
        /// <summary>The unload runs inside a gated zone chain (every living player has passed): no extra levels are kept
        /// below the lowest living player. An ungated script (first player only) keeps <see cref="Streaming.KeepBelow"/>.</summary>
        public static bool Relaxed => _depth > 0 && Interact.Doors.InGatedChain;
        public static int Runs;

        public static int LodsDropped;

        public static void Enter() { _depth++; Runs++; }
        public static void Exit() { if (_depth > 0) _depth--; }

        /// <summary>
        /// After the unload: levels before the current one that survived (a teammate's dead body still lies there, or this
        /// machine's own current level is protected) keep existing, but their LOD stand-in must not reappear behind the
        /// players (vanilla destroyed it with the level). The LOD is visual only; LoadUnload skips a destroyed LOD.
        /// </summary>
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
