using System;
using System.Collections;
using System.Reflection;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.World
{
    /// <summary>
    /// Safety net: SpawnSettings.GetEffectiveSpawnChance reads per-profile state (unlockAll setting, progression
    /// unlocks, local save flags). Clients never generate the level list (the host chain is authoritative), but any
    /// spawn roll that still runs on a client is evaluated with the host's inputs from <see cref="SessionConfig"/>.
    /// This is a faithful re-implementation of the vanilla method with only those inputs substituted; if any member
    /// cannot be resolved it falls back to vanilla.
    /// </summary>
    [HarmonyPatch(typeof(SpawnTable.SpawnSettings), nameof(SpawnTable.SpawnSettings.GetEffectiveSpawnChance))]
    internal static class Patch_SpawnSettings_GetEffectiveSpawnChance
    {
        private static readonly Type T = typeof(SpawnTable.SpawnSettings);
        private static readonly FieldInfo
            fSpawnChance = AccessTools.Field(T, "spawnChance"), fChanceMultiplier = AccessTools.Field(T, "chanceMultiplier"),
            fForceIfUnlockAll = AccessTools.Field(T, "forceIfUnlockAll"), fUseProgression = AccessTools.Field(T, "useProgressionUnlock"),
            fUnlockName = AccessTools.Field(T, "unlockName"), fUseFlags = AccessTools.Field(T, "useFlags"),
            fFlagBlacklist = AccessTools.Field(T, "flagBlacklist"), fFlagWhitelist = AccessTools.Field(T, "flagWhitelist"),
            fFlagUsesUnlockAll = AccessTools.Field(T, "flagUsesUnlockAll"), fUseDifficulty = AccessTools.Field(T, "useDifficulty"),
            fDifficultyMin = AccessTools.Field(T, "difficultyMin"), fDifficultyMax = AccessTools.Field(T, "difficultyMax"),
            fUseStats = AccessTools.Field(T, "useStats"), fSessionStat = AccessTools.Field(T, "sessionStat"),
            fSessionStatMin = AccessTools.Field(T, "sessionStatMin"), fSessionStatMax = AccessTools.Field(T, "sessionStatMax"),
            fSessionStatModifier = AccessTools.Field(T, "sessionStatModifier"), fUseHardMode = AccessTools.Field(T, "useHardMode"),
            fHardModeMult = AccessTools.Field(T, "hardModeMult"), fHardModeOnly = AccessTools.Field(T, "hardModeOnly"),
            fCheckStatList = AccessTools.Field(T, "checkStatList"), fStatCheckers = AccessTools.Field(T, "statCheckers"),
            fAscentMin = AccessTools.Field(T, "ascentMin"), fAscentMax = AccessTools.Field(T, "ascentMax"),
            fUseAscent = AccessTools.Field(T, "useAscent"), fAscentModifier = AccessTools.Field(T, "ascentSpawnModifier"),
            fSettingModules = AccessTools.Field(T, "settingModules"), fHardModeMin = AccessTools.Field(T, "hardModeMin");
        private static readonly MethodInfo mCheckStat = AccessTools.Method(T, "CheckStat");
        private static bool? _resolved;

        private static bool Resolved()
        {
            if (_resolved.HasValue) return _resolved.Value;
            foreach (var f in typeof(Patch_SpawnSettings_GetEffectiveSpawnChance).GetFields(BindingFlags.NonPublic | BindingFlags.Static))
                if (f.FieldType == typeof(FieldInfo) && f.GetValue(null) == null) { _resolved = false; CtLog.Warn("[World] SpawnSettings normalization disabled: missing " + f.Name); return false; }
            _resolved = mCheckStat != null;
            return _resolved.Value;
        }

        private static T1 G<T1>(FieldInfo f, object o) => (T1)f.GetValue(o);

        private static bool Prefix(SpawnTable.SpawnSettings __instance, ref float __result)
        {
            var cfg = ConfigOverride.Active;
            if (cfg == null || __instance == null || !Resolved()) return true;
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
            float num = G<float>(fSpawnChance, s) * G<float>(fChanceMultiplier, s);
            var mode = CL_GameManager.GetCurrentGamemode();
            if (G<bool>(fForceIfUnlockAll, s) && ((mode != null && mode.IsCompetitive()) || cfg.UnlockAll)) return 1f;
            if (G<bool>(fUseProgression, s) && !cfg.HasProgression(G<string>(fUnlockName, s))) return 0f;
            if (G<bool>(fUseFlags, s))
            {
                if (fFlagBlacklist.GetValue(s) is IEnumerable black)
                    foreach (string f in black) if (CL_GameManager.HasActiveFlag(f)) return 0f;
                if (fFlagWhitelist.GetValue(s) is ICollection white && white.Count > 0)
                {
                    bool any = false, unlockAll = G<bool>(fFlagUsesUnlockAll, s);
                    foreach (string f in white) if (CL_GameManager.HasActiveFlag(f, unlockAll)) any = true;
                    if (!any) return 0f;
                }
            }
            if (G<bool>(fUseDifficulty, s))
                num *= Mathf.Clamp01((CL_GameManager.currentDifficulty - G<float>(fDifficultyMin, s)) / (G<float>(fDifficultyMax, s) - G<float>(fDifficultyMin, s)));
            if (G<bool>(fUseStats, s))
            {
                float t = Mathf.Clamp01(((float)StatManager.GetStatisticInt(StatManager.sessionStats, G<string>(fSessionStat, s)) - G<float>(fSessionStatMin, s))
                                         / (G<float>(fSessionStatMax, s) - G<float>(fSessionStatMin, s)));
                num *= G<AnimationCurve>(fSessionStatModifier, s).Evaluate(t);
            }
            if (G<bool>(fUseHardMode, s))
            {
                if (CL_GameManager.IsHardmode()) num *= G<float>(fHardModeMult, s);
                else if (G<bool>(fHardModeOnly, s)) return 0f;
            }
            if (G<bool>(fCheckStatList, s) && fStatCheckers.GetValue(s) is IEnumerable checks)
                foreach (var c in checks) if (!(bool)mCheckStat.Invoke(s, new[] { c })) return 0f;
            float t2 = Mathf.Clamp01((CL_GameManager.gMan.GetPlayerBestTravelDistance() - G<float>(fAscentMin, s)) / (G<float>(fAscentMax, s) - G<float>(fAscentMin, s)));
            num *= G<bool>(fUseAscent, s) ? G<AnimationCurve>(fAscentModifier, s).Evaluate(t2) : 1f;
            if (fSettingModules.GetValue(s) is IList mods && mods.Count > 0)
                foreach (var m in mods)
                {
                    if (m == null) continue;
                    num *= ((SpawnSettingModule)m).Check();
                }
            if (CL_GameManager.IsHardmode()) num = Mathf.Max(num, G<float>(fHardModeMin, s));
            return num;
        }
    }
}
