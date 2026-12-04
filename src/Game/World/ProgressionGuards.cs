using System;
using ClimbTogether.Networking;
using HarmonyLib;
using Newtonsoft.Json;

namespace ClimbTogether.Game.World
{
    /// <summary>
    /// A session is a sandbox for the player's profile:
    /// <list type="bullet">
    /// <item>no leaderboard submission (sessions are custom-seed runs; M_Gamemode.Finish additionally forces it),</item>
    /// <item>no achievements (CL_AchievementManager.SetAchievementValue),</item>
    /// <item>no stat/profile save (StatManager.SaveStats) mid-run. When the run ends (all players dead → game over on
    /// every peer, or a win) every machine runs the vanilla end-of-run save for its own player (score-screen SaveStats:
    /// session stats into lifetime/gamemode stats, unlocks, run roaches into the bank, achievements file), and the
    /// session-end profile restore keeps that saved state,</item>
    /// <item>no session saves / disk checkpoints on disk, no session-save loading or deletion, no in-place world
    /// regeneration from a save (CL_SaveManager.SaveSession/SaveSessionToFile/SaveLastSessionToFile/LoadSession/LoadSave/
    /// DeleteSessionSave). Disk revives therefore cannot regenerate a client's world; co-op death is WS-D's flow.
    /// Exceptions: the host's co-op save (CoopSaves.Writing: SaveSession without a file, kept in the co-op save) and a
    /// co-op continue (CoopSaves.ContinueLoading: LoadSession/LoadSave on the co-op session data). A vanilla delete
    /// moves the co-op save of that mode aside instead (CoopSaves.OnVanillaDelete).</item>
    /// <item>the in-memory profile (StatManager.saveData: flags incl. hasvisited-, banks, stats) is snapshotted when the
    /// session starts and restored when it ends, so nothing that happened in the session (remote flags, hasvisited-
    /// from OnEnter, shared roaches) can reach the save file afterwards.</item>
    /// </list>
    /// </summary>
    internal static class ProgressionGuards
    {
        private static string _snapshot;
        private static int _blockedLogs;
        public static int RunEndSaves;

        /// <summary>
        /// The run is over on this machine: vanilla EndGameSequence (every player dead → DeathFlow game over on every
        /// peer, or a win) set <c>CL_GameManager.runHasEnded</c> before its score screen saves. Each machine then writes
        /// its own player's profile (vanilla StatManager.SaveStats). Mid-run it is never set (InitializeGlobals clears it).
        /// </summary>
        internal static bool RunEndSaveAllowed => CL_GameManager.runHasEnded && CL_GameManager.gMan != null;

        /// <summary>
        /// UI lobby (UI/Lobby): set around the setup screen's own save (host PLAY, client READY) in the main menu. It
        /// persists the player's menu choices (gamemode settings, trinkets &amp; bindings) exactly as vanilla PLAY does;
        /// without it they were lost, because every scene load re-reads the profile from disk.
        /// </summary>
        internal static bool MenuChoicesSave;

        internal static void Blocked(string what)
        {
            if (_blockedLogs++ < 50) CtLog.Info($"[World] {what} skipped (multiplayer session)");
        }

        internal static void SnapshotProfile()
        {
            _snapshot = null;
            try
            {
                if (StatManager.saveData != null) _snapshot = JsonConvert.SerializeObject(StatManager.saveData);
            }
            catch (Exception e) { CtLog.Warn("[World] profile snapshot failed (session changes may persist): " + e.Message); }
        }

        internal static void RestoreProfile()
        {
            if (_snapshot == null) return;
            try
            {
                var restored = JsonConvert.DeserializeObject<StatManager.SaveData>(_snapshot);
                if (restored != null)
                {
                    StatManager.saveData = restored;
                    CtLog.Info("[World] profile data restored to its pre-session state");
                }
            }
            catch (Exception e) { CtLog.Error("[World] profile restore failed", e); }
            _snapshot = null;
        }
    }

    [CriticalPatch]
    [HarmonyPatch(typeof(StatManager), nameof(StatManager.SaveStats))]
    internal static class Patch_StatManager_SaveStats
    {
        private static bool Prefix(out bool __state)
        {
            __state = false;
            if (!Net.Active) return true;
            if (ProgressionGuards.RunEndSaveAllowed)
            {
                __state = true;
                ProgressionGuards.RunEndSaves++;
                CtLog.Info($"[World] run ended (game over / win): saving this player's profile (StatManager.SaveStats, allowScores={(CL_GameManager.gMan != null && CL_GameManager.gMan.allowScores)}, cheated={CommandConsole.hasCheated})");
                return true;
            }
            if (ProgressionGuards.MenuChoicesSave && UnityEngine.SceneManagement.SceneManager.GetActiveScene().name == RunLifecycle.MenuScene)
            {
                __state = true;
                CtLog.Info("[World] saving this player's menu choices (gamemode setup screen)");
                return true;
            }
            ProgressionGuards.Blocked("StatManager.SaveStats");
            return false;
        }

        // The written profile is the new base: the session-end restore must not roll it back.
        private static void Postfix(bool __state) { if (__state) ProgressionGuards.SnapshotProfile(); }
    }

    [HarmonyPatch(typeof(CL_AchievementManager), nameof(CL_AchievementManager.SetAchievementValue))]
    internal static class Patch_CL_AchievementManager_SetAchievementValue
    {
        private static bool Prefix() => !Net.Active;
    }

    /// <summary>Belt and braces: Finish's leaderboard/win-bonus part is skipped by forcing customSeed for the call.</summary>
    [HarmonyPatch(typeof(M_Gamemode), nameof(M_Gamemode.Finish))]
    internal static class Patch_M_Gamemode_Finish
    {
        private static void Prefix(out bool __state)
        {
            __state = WorldLoader.customSeed;
            if (Net.Active) WorldLoader.customSeed = true;
        }

        private static void Finalizer(bool __state) { WorldLoader.customSeed = __state || Net.Active; }
    }

    [HarmonyPatch(typeof(CL_SaveManager), nameof(CL_SaveManager.SaveSession))]
    internal static class Patch_CL_SaveManager_SaveSession
    {
        private static bool Prefix(ref CL_SaveManager.SessionSave __result)
        {
            if (!Net.Active || CoopSaves.Writing) return true; // co-op save: saveToFile:false, kept in memory (CoopSaves)
            ProgressionGuards.Blocked("CL_SaveManager.SaveSession");
            __result = null;
            return false;
        }
    }

    [CriticalPatch]
    [HarmonyPatch(typeof(CL_SaveManager), nameof(CL_SaveManager.SaveSessionToFile))]
    internal static class Patch_CL_SaveManager_SaveSessionToFile
    {
        private static bool Prefix() { if (!Net.Active) return true; ProgressionGuards.Blocked("SaveSessionToFile"); return false; }
    }

    [HarmonyPatch(typeof(CL_SaveManager), nameof(CL_SaveManager.SaveLastSessionToFile))]
    internal static class Patch_CL_SaveManager_SaveLastSessionToFile
    {
        private static bool Prefix() { if (!Net.Active) return true; ProgressionGuards.Blocked("SaveLastSessionToFile"); return false; }
    }

    [CriticalPatch]
    [HarmonyPatch(typeof(CL_SaveManager), "DeleteSessionSave")]
    internal static class Patch_CL_SaveManager_DeleteSessionSave
    {
        private static bool Prefix(string gamemodeName, bool hardmode)
        {
            if (!Net.Active) return true;
            ProgressionGuards.Blocked("DeleteSessionSave");
            CoopSaves.OnVanillaDelete(gamemodeName, hardmode); // the co-op save of that mode ends the same way
            return false;
        }
    }

    [CriticalPatch]
    [HarmonyPatch(typeof(CL_SaveManager), nameof(CL_SaveManager.LoadSession))]
    internal static class Patch_CL_SaveManager_LoadSession
    {
        private static bool Prefix() { if (!Net.Active || CoopSaves.ContinueLoading) return true; ProgressionGuards.Blocked("LoadSession"); return false; }
    }

    /// <summary>Loading a save state rebuilds the world in place (disk revive, ResetWorld): never in a session.</summary>
    [CriticalPatch]
    [HarmonyPatch(typeof(CL_SaveManager), nameof(CL_SaveManager.LoadSave))]
    internal static class Patch_CL_SaveManager_LoadSave
    {
        private static bool Prefix() { if (!Net.Active || CoopSaves.ContinueLoading) return true; ProgressionGuards.Blocked("CL_SaveManager.LoadSave (world regeneration)"); return false; }
    }
}
