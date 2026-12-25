using System.Collections;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;
using BranchInfo = WorldLoader.BranchInfo;
using LevelInfo = WorldLoader.LevelInfo;
using GenerationParameters = WorldLoader.GenerationParameters;

namespace ClimbTogether.Game.World
{

    [CriticalPatch]
    [HarmonyPatch(typeof(WorldLoader), "GenerateLevels")]
    internal static class Patch_WorldLoader_GenerateLevels
    {
        private static bool Prefix(WorldLoader __instance, BranchInfo branch, ref GenerationParameters genParams, ref IEnumerator __result)
            => LevelChain.GenerateLevelsPrefix(__instance, branch, ref genParams, ref __result);
    }

    [CriticalPatch]
    [HarmonyPatch(typeof(M_Level), nameof(M_Level.OnSpawn))]
    internal static class Patch_M_Level_OnSpawn
    {
        private static void Prefix(M_Level __instance, ref M_Region r, ref M_Subregion s) => LevelChain.OnSpawnPrefix(__instance, ref r, ref s);
        private static void Postfix(M_Level __instance) => LevelChain.OnSpawnPostfix(__instance);
    }

    [CriticalPatch]
    [HarmonyPatch(typeof(M_Level), nameof(M_Level.SetFlipped))]
    internal static class Patch_M_Level_SetFlipped
    {
        private static bool Prefix(M_Level __instance) => LevelChain.SetFlippedPrefix(__instance);
        private static void Postfix(M_Level __instance, bool b) => LevelChain.SetFlippedPostfix(__instance, b);
    }

    [CriticalPatch]
    [HarmonyPatch(typeof(M_Level), nameof(M_Level.Initialize))]
    internal static class Patch_M_Level_Initialize
    {
        private static void Prefix(M_Level __instance, ref int seed) => LevelChain.InitializePrefix(__instance, ref seed);
        private static void Postfix(M_Level __instance) => LevelChain.InitializePostfix(__instance);
    }

    [HarmonyPatch(typeof(M_Level), nameof(M_Level.AddEnableLoadState))]
    internal static class Patch_M_Level_AddEnableLoadState
    {
        private static void Postfix(M_Level __instance, string s) => LevelChain.NoteLoadState(__instance, s);
    }

    [HarmonyPatch(typeof(M_Level), nameof(M_Level.PlayLoadState))]
    internal static class Patch_M_Level_PlayLoadState
    {
        private static bool Prefix(M_Level __instance, string s)
        {
            if (!Net.IsClient || !RunLifecycle.ClientFollowing) return true;
            LevelChain.ClientPlayLoadState(__instance, s);
            return false;
        }
    }

    [CriticalPatch]
    [HarmonyPatch(typeof(HandholdManager), nameof(HandholdManager.LoadHandholds))]
    internal static class Patch_HandholdManager_LoadHandholds
    {
        private static void Postfix(GameObject g) => LevelChain.LevelHierarchyReady(g);
    }

    [HarmonyPatch(typeof(LevelInfo), nameof(LevelInfo.DestroyLevelObject))]
    internal static class Patch_LevelInfo_DestroyLevelObject
    {
        private static void Prefix(LevelInfo __instance) => LevelChain.OnLevelDestroyed(__instance);
    }

    [HarmonyPatch(typeof(WorldLoader), "OnDestroy")]
    internal static class Patch_WorldLoader_OnDestroy
    {
        private static void Postfix(WorldLoader __instance)
        {
            if (WorldLoader.instance == null || WorldLoader.instance == __instance) LevelChain.ClearAll();
        }
    }


    [HarmonyPatch(typeof(M_Level), nameof(M_Level.DoesPauseGeneration))]
    internal static class Patch_M_Level_DoesPauseGeneration
    {
        private static bool Prefix(M_Level __instance, ref bool __result)
        {
            if (!LevelChain.InForcedGen(__instance)) return true;
            __result = false; return false;
        }
    }

    [HarmonyPatch(typeof(M_Level), nameof(M_Level.IsPausingGeneration))]
    internal static class Patch_M_Level_IsPausingGeneration
    {
        private static bool Prefix(M_Level __instance, ref bool __result)
        {
            if (!LevelChain.InForcedGen(__instance)) return true;
            __result = false; return false;
        }
    }

    [HarmonyPatch(typeof(M_Level), nameof(M_Level.IsLastLevel))]
    internal static class Patch_M_Level_IsLastLevel
    {
        private static bool Prefix(M_Level __instance, ref bool __result)
        {
            if (!LevelChain.InForcedGen(__instance)) return true;
            __result = false; return false;
        }
    }

    [CriticalPatch]
    [HarmonyPatch(typeof(WorldLoader), nameof(WorldLoader.RestartGenerationFromLevelList))]
    internal static class Patch_WorldLoader_RestartGenerationFromLevelList
    {
        private static bool Prefix()
        {
            if (!Net.Active) return true;
            if (Net.IsClient)
            {
                CtLog.Warn("[World] client world regeneration blocked (the host's world is authoritative)");
                return false;
            }
            LevelChain.HostResetPending = true;
            LevelChain.UnloadSkyboxes();
            ReloadSpot.WorldReset();
            CtLog.Info("[World] host regenerates the world; clients will rebuild from the next chunk");
            return true;
        }
    }

    [HarmonyPatch(typeof(M_Subregion), nameof(M_Subregion.OnGenerateSubregion))]
    internal static class Patch_M_Subregion_OnGenerateSubregion
    {
        private static bool Prefix() => !Net.IsClient;
    }

    [HarmonyPatch(typeof(WorldLoader), nameof(WorldLoader.Initialize))]
    internal static class Patch_WorldLoader_Initialize
    {
        private static void Postfix()
        {
            RunLifecycle.SeedPicked = WorldLoader.customSeed;
            if (Net.Active) WorldLoader.customSeed = true;
        }
    }
}
