using System;
using System.Reflection;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.World
{
    [HarmonyPatch(typeof(SpawnTable.SpawnSettings), nameof(SpawnTable.SpawnSettings.GetEffectiveSpawnChance))]
    internal static class Patch_SpawnSettings_GetEffectiveSpawnChance
    {
        private static readonly MethodInfo mCheckStat = AccessTools.Method(typeof(SpawnTable.SpawnSettings), "CheckStat");
        private static readonly object[] _checkArgs = new object[1];

        private static bool Prefix(SpawnTable.SpawnSettings __instance, ref float __result)
        {
            var cfg = ConfigOverride.Active;
            if (cfg == null || __instance == null || mCheckStat == null) return true;
            try
            {
                __result = Compute(__instance, cfg);
                return false;
            }
            catch (Exception e)
            {
                CtLog.Debug("[World] SpawnSettings normalization fell back to vanilla: " + e.Message);
                return true;
            }
        }

        private static float Compute(SpawnTable.SpawnSettings s, SessionConfig cfg)
        {
            float num = s.spawnChance * s.chanceMultiplier;
            var mode = CL_GameManager.GetCurrentGamemode();
            if (s.forceIfUnlockAll && ((mode != null && mode.IsCompetitive()) || cfg.UnlockAll)) return 1f;
            if (s.useProgressionUnlock && !cfg.HasProgression(s.unlockName)) return 0f;
            if (s.useFlags)
            {
                if (s.flagBlacklist != null)
                    foreach (string f in s.flagBlacklist) if (CL_GameManager.HasActiveFlag(f)) return 0f;
                if (s.flagWhitelist != null && s.flagWhitelist.Count > 0)
                {
                    bool any = false;
                    foreach (string f in s.flagWhitelist) if (CL_GameManager.HasActiveFlag(f, s.flagUsesUnlockAll)) any = true;
                    if (!any) return 0f;
                }
            }
            if (s.useDifficulty)
                num *= Mathf.Clamp01((CL_GameManager.currentDifficulty - s.difficultyMin) / (s.difficultyMax - s.difficultyMin));
            if (s.useStats)
            {
                float t = Mathf.Clamp01(((float)StatManager.GetStatisticInt(StatManager.sessionStats, s.sessionStat) - s.sessionStatMin)
                                         / (s.sessionStatMax - s.sessionStatMin));
                num *= s.sessionStatModifier.Evaluate(t);
            }
            if (s.useHardMode)
            {
                if (CL_GameManager.IsHardmode()) num *= s.hardModeMult;
                else if (s.hardModeOnly) return 0f;
            }
            if (s.checkStatList && s.statCheckers != null)
                foreach (var c in s.statCheckers)
                {
                    _checkArgs[0] = c;
                    if (!(bool)mCheckStat.Invoke(s, _checkArgs)) return 0f;
                }
            float t2 = Mathf.Clamp01((CL_GameManager.gMan.GetPlayerBestTravelDistance() - s.ascentMin) / (s.ascentMax - s.ascentMin));
            num *= s.useAscent ? s.ascentSpawnModifier.Evaluate(t2) : 1f;
            if (s.settingModules != null && s.settingModules.Count > 0)
                foreach (var m in s.settingModules)
                {
                    if (m == null) continue;
                    num *= m.Check();
                }
            if (CL_GameManager.IsHardmode()) num = Mathf.Max(num, s.hardModeMin);
            return num;
        }
    }
}
