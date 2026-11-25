using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.World
{
    /// <summary>
    /// Cached reflection access to private game members used by the World module. Every accessor is resolved
    /// defensively: a missing member logs once and yields a null/default instead of throwing a type initializer error.
    /// </summary>
    internal static class GameAccess
    {
        // ---- WorldLoader ----
        public static readonly AccessTools.FieldRef<WorldLoader, bool> WL_loading = Ref<WorldLoader, bool>("loading");
        public static readonly AccessTools.FieldRef<WorldLoader, int> WL_idCounter = Ref<WorldLoader, int>("idCounter");
        public static readonly AccessTools.FieldRef<WorldLoader, List<WorldLoader.BranchInfo>> WL_branches = Ref<WorldLoader, List<WorldLoader.BranchInfo>>("branches");
        public static readonly AccessTools.FieldRef<WorldLoader.LevelInfo, WorldLoader.BranchInfo.LevelId> LI_levelID = Ref<WorldLoader.LevelInfo, WorldLoader.BranchInfo.LevelId>("levelID");
        public static readonly AccessTools.FieldRef<WorldLoader.BranchInfo, List<WorldLoader.BranchInfo.LevelId>> BI_levelIDs = Ref<WorldLoader.BranchInfo, List<WorldLoader.BranchInfo.LevelId>>("levelIDs");
        private static readonly FieldInfo WL_presetSeed = Field(typeof(WorldLoader), "presetSeed");
        private static readonly FieldInfo WL_safeAreaCount = Field(typeof(WorldLoader), "safeAreaCount");
        public static readonly MethodInfo WL_GenerateLevels = Method(typeof(WorldLoader), "GenerateLevels");
        public static readonly MethodInfo WL_UnloadAllLevels = Method(typeof(WorldLoader), "UnloadAllLevels");

        // ---- M_Level ----
        public static readonly AccessTools.FieldRef<M_Level, bool> ML_flipped = Ref<M_Level, bool>("flipped");
        public static readonly AccessTools.FieldRef<M_Level, bool> ML_isPausingGeneration = Ref<M_Level, bool>("isPausingGeneration");
        public static readonly AccessTools.FieldRef<M_Level, int> ML_levelSeed = Ref<M_Level, int>("levelSeed");
        public static readonly AccessTools.FieldRef<M_Level, int> ML_safeAreaID = Ref<M_Level, int>("safeAreaID");

        // ---- CL_GameManager ----
        public static readonly AccessTools.FieldRef<CL_GameManager, float> GM_currentWorldOffset = Ref<CL_GameManager, float>("currentWorldOffset");
        public static readonly AccessTools.FieldRef<CL_GameManager, Dictionary<string, CL_GameManager.SessionFlag>> GM_sessionFlagDict =
            Ref<CL_GameManager, Dictionary<string, CL_GameManager.SessionFlag>>("sessionFlagDict");
        public static readonly AccessTools.FieldRef<CL_GameManager, bool> GM_loading = Ref<CL_GameManager, bool>("loading");
        private static readonly FieldInfo GM_tempTimeScaleMult = Field(typeof(CL_GameManager), "tempTimeScaleMult");
        private static readonly FieldInfo GM_playerPerceivedTimeScale = Field(typeof(CL_GameManager), "playerPerceivedTimeScale");
        private static readonly FieldInfo GM_gamemodeArgs = Field(typeof(CL_GameManager), "gamemodeArgs");
        private static readonly MethodInfo GM_RebuildSessionFlagDictionary = Method(typeof(CL_GameManager), "RebuildSessionFlagDictionary");
        private static readonly PropertyInfo GM_showCursor = AccessTools.Property(typeof(CL_GameManager), "showCursor");

        // ---- CL_ProgressionManager ----
        private static readonly FieldInfo PM_progressionDict = Field(typeof(CL_ProgressionManager), "progressionDict");

        public static bool WorldLoaderLoading(WorldLoader wl) => wl != null && WL_loading != null && WL_loading(wl);

        public static IEnumerator GenerateLevels(WorldLoader wl, WorldLoader.BranchInfo branch, WorldLoader.GenerationParameters p)
            => WL_GenerateLevels == null ? null : (IEnumerator)WL_GenerateLevels.Invoke(wl, new object[] { branch, p });

        public static void SetPresetSeed(int seed)
        {
            if (WL_presetSeed != null) WL_presetSeed.SetValue(null, seed);
            else WorldLoader.SetPresetSeed(seed.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        public static int SafeAreaCount
        {
            get => WL_safeAreaCount != null ? (int)WL_safeAreaCount.GetValue(null) : 0;
            set { if (WL_safeAreaCount != null) WL_safeAreaCount.SetValue(null, value); }
        }

        public static float TempTimeScaleMult => GM_tempTimeScaleMult != null ? (float)GM_tempTimeScaleMult.GetValue(null) : 1f;

        public static void SetPlayerPerceivedTimeScale(float v) { if (GM_playerPerceivedTimeScale != null) GM_playerPerceivedTimeScale.SetValue(null, v); }

        public static List<string> GamemodeArgs => GM_gamemodeArgs?.GetValue(null) as List<string>;

        public static void RebuildSessionFlagDictionary(CL_GameManager gm) { if (gm != null) GM_RebuildSessionFlagDictionary?.Invoke(gm, null); }

        public static void SetShowCursor(bool v) { try { GM_showCursor?.SetValue(null, v); } catch (Exception e) { CtLog.Debug("showCursor: " + e.Message); } }

        public static IDictionary ProgressionDict => PM_progressionDict?.GetValue(null) as IDictionary;

        public static float WorldOffset(CL_GameManager gm) => gm != null && GM_currentWorldOffset != null ? GM_currentWorldOffset(gm) : 0f;

        /// <summary>Game-side level instance id of a LevelInfo (WorldLoader idCounter value), -1 if unknown.</summary>
        public static int GameId(WorldLoader.LevelInfo li)
        {
            if (li == null || LI_levelID == null) return -1;
            var id = LI_levelID(li);
            return id != null ? id.id : -1;
        }

        public static IEnumerable<WorldLoader.BranchInfo> Branches(WorldLoader wl)
        {
            if (wl == null) yield break;
            var list = WL_branches != null ? WL_branches(wl) : null;
            bool sawCurrent = false;
            if (list != null)
                foreach (var b in list) { if (b == null) continue; if (b == wl.currentBranch) sawCurrent = true; yield return b; }
            if (!sawCurrent && wl.currentBranch != null) yield return wl.currentBranch;
        }

        // ---- helpers ----
        private static AccessTools.FieldRef<T, F> Ref<T, F>(string name)
        {
            try { return AccessTools.FieldRefAccess<T, F>(name); }
            catch (Exception e) { CtLog.Error($"[World] missing field {typeof(T).Name}.{name}: {e.Message}"); return null; }
        }

        private static FieldInfo Field(Type t, string name)
        {
            var f = AccessTools.Field(t, name);
            if (f == null) CtLog.Error($"[World] missing field {t.Name}.{name}");
            return f;
        }

        private static MethodInfo Method(Type t, string name)
        {
            var m = AccessTools.Method(t, name);
            if (m == null) CtLog.Error($"[World] missing method {t.Name}.{name}");
            return m;
        }
    }
}
