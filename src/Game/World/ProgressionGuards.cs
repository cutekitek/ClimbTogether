using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;
using Newtonsoft.Json;

namespace ClimbTogether.Game.World
{
    internal static class ProgressionGuards
    {
        private static readonly System.Reflection.MethodInfo WriteProfile = AccessTools.Method(typeof(StatManager), "SaveJsonDiffed").MakeGenericMethod(typeof(StatManager.SaveData));
        private static readonly AccessTools.FieldRef<StatManager, string> ProfilePath = AccessTools.FieldRefAccess<StatManager, string>("filePath");
        private static string _snapshot;
        private static bool _snapshotTried, _unsavedRun;
        private static readonly Dictionary<string, string> _savedFlags = new Dictionary<string, string>();
        private static int _blockedLogs;
        public static int RunEndSaves;

        internal static bool RunEndSaveAllowed => CL_GameManager.runHasEnded && CL_GameManager.gMan != null;

        internal static bool MenuChoicesSave;

        internal static bool Cheated => CommandConsole.hasCheated && (CL_GameManager.gamemode == null || !CL_GameManager.gamemode.allowCheatedScores);

        internal static bool FlagSaved(string name, string data) => _savedFlags.TryGetValue(name, out var saved) && saved == (data ?? "");

        internal static void SessionStarted()
        {
            SnapshotProfile();
            _unsavedRun = CL_GameManager.gMan != null && !NetScene.InMenu;
        }

        internal static void Blocked(string what)
        {
            if (_blockedLogs++ < 50) CtLog.Info($"[World] {what} skipped (multiplayer session)");
        }

        internal static void EnsureSnapshot() { if (_snapshot == null && !_snapshotTried && StatManager.saveData != null) SnapshotProfile(); }

        internal static void SnapshotProfile()
        {
            _snapshot = null;
            _unsavedRun = false;
            if (StatManager.saveData == null) return;
            _snapshotTried = true;
            try
            {
                _snapshot = JsonConvert.SerializeObject(StatManager.saveData);
                ListFlags(StatManager.saveData);
            }
            catch (Exception e) { CtLog.Warn("[World] profile snapshot failed (session changes may persist): " + e.Message); }
        }

        private static void ListFlags(StatManager.SaveData data)
        {
            _savedFlags.Clear();
            if (data.flags == null) return;
            foreach (var flag in data.flags)
                if (flag != null && flag.value && flag.name != null) _savedFlags[flag.name] = flag.data ?? "";
        }

        private static StatManager.SaveData Read(string json)
        {
            var data = JsonConvert.DeserializeObject<StatManager.SaveData>(json);
            data?.gameStats?.InitializeDictionary();
            if (data?.gameModes != null)
                foreach (var mode in data.gameModes) mode?.stats?.InitializeDictionary();
            return data;
        }

        internal static bool Persist(Action<StatManager.SaveData> change)
        {
            if (_snapshot == null || _unsavedRun || StatManager.instance == null) { CtLog.Warn("[World] unlocks not saved to the profile yet: no profile loaded"); return false; }
            try
            {
                var data = Read(_snapshot);
                if (data == null) return false;
                change(data);
                _snapshot = JsonConvert.SerializeObject(data);
                ListFlags(data);
                WriteProfile.Invoke(null, new object[] { ProfilePath(StatManager.instance), data });
                return true;
            }
            catch (Exception e) { CtLog.Error("[World] saving unlocks to the profile", e); return false; }
        }

        internal static void RestoreProfile()
        {
            _snapshotTried = _unsavedRun = false;
            _savedFlags.Clear();
            if (_snapshot == null) return;
            try
            {
                var restored = Read(_snapshot);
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
                SharedUnlocks.Flush();
                __state = !ProgressionGuards.Cheated;
                ProgressionGuards.RunEndSaves++;
                CtLog.Info($"[World] run ended (game over / win): saving this player's profile (StatManager.SaveStats, allowScores={(CL_GameManager.gMan != null && CL_GameManager.gMan.allowScores)}, cheated={CommandConsole.hasCheated})");
                return true;
            }
            if (ProgressionGuards.MenuChoicesSave && NetScene.InMenu)
            {
                __state = !ProgressionGuards.Cheated;
                CtLog.Info("[World] saving this player's menu choices (gamemode setup screen)");
                return true;
            }
            ProgressionGuards.Blocked("StatManager.SaveStats");
            return false;
        }

        private static void Postfix(bool __state) { if (__state) ProgressionGuards.SnapshotProfile(); }
    }

    [HarmonyPatch(typeof(StatManager))]
    internal static class Patch_StatManager_Load
    {
        [HarmonyPatch(nameof(StatManager.LoadStats))]
        [HarmonyPrefix]
        private static void BeforeLoad() { if (Net.Active) SharedUnlocks.Flush(); }

        [HarmonyPatch("Awake")]
        [HarmonyPostfix]
        private static void Loaded() { if (Net.Active) ProgressionGuards.SnapshotProfile(); }
    }

    [HarmonyPatch(typeof(CL_AchievementManager), nameof(CL_AchievementManager.SetAchievementValue))]
    internal static class Patch_CL_AchievementManager_SetAchievementValue
    {
        private static bool Prefix(string name, out bool __state)
        {
            __state = false;
            if (!Net.Active) return true;
            if (!SharedUnlocks.Active) return false;
            __state = SharedUnlocks.Has(name);
            return true;
        }

        private static void Postfix(string name, bool b, bool __state)
        {
            if (b && Net.Active) SharedUnlocks.AchievementSet(name, __state);
        }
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
        private static bool Prefix(bool removeLastDisk)
        {
            if (!Net.Active) return true;
            ProgressionGuards.Blocked("SaveLastSessionToFile");
            CoopSaves.WriteLastSession(removeLastDisk);
            return false;
        }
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
