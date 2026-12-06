using System;
using ClimbTogether.Networking;
using HarmonyLib;
using Newtonsoft.Json;

namespace ClimbTogether.Game.World
{
    internal static class ProgressionGuards
    {
        private static string _snapshot;
        private static int _blockedLogs;
        public static int RunEndSaves;

        internal static bool RunEndSaveAllowed => CL_GameManager.runHasEnded && CL_GameManager.gMan != null;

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

        private static void Postfix(bool __state) { if (__state) ProgressionGuards.SnapshotProfile(); }
    }

    [HarmonyPatch(typeof(CL_AchievementManager), nameof(CL_AchievementManager.SetAchievementValue))]
    internal static class Patch_CL_AchievementManager_SetAchievementValue
    {
        private static bool Prefix() => !Net.Active;
    }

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
            if (!Net.Active || CoopSaves.Writing) return true;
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
            CoopSaves.OnVanillaDelete(gamemodeName, hardmode);
            return false;
        }
    }

    [CriticalPatch]
    [HarmonyPatch(typeof(CL_SaveManager), nameof(CL_SaveManager.LoadSession))]
    internal static class Patch_CL_SaveManager_LoadSession
    {
        private static bool Prefix() { if (!Net.Active || CoopSaves.ContinueLoading) return true; ProgressionGuards.Blocked("LoadSession"); return false; }
    }

    [CriticalPatch]
    [HarmonyPatch(typeof(CL_SaveManager), nameof(CL_SaveManager.LoadSave))]
    internal static class Patch_CL_SaveManager_LoadSave
    {
        private static bool Prefix() { if (!Net.Active || CoopSaves.ContinueLoading) return true; ProgressionGuards.Blocked("CL_SaveManager.LoadSave (world regeneration)"); return false; }
    }
}
