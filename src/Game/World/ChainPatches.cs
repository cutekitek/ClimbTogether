using System.Collections;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;
using BranchInfo = WorldLoader.BranchInfo;
using LevelInfo = WorldLoader.LevelInfo;
using GenerationParameters = WorldLoader.GenerationParameters;

namespace ClimbTogether.Game.World
{
    // Level-chain patches. Bookkeeping (records, flip capture) runs in single player too because a session can start
    // mid-run; it never changes game behaviour. Everything that alters behaviour is gated on Net.IsClient / Net.Active.

    /// <summary>
    /// Clients: every level generation (initial LoadWorldRoutine, branch generation, any stray call) is replaced by a
    /// coroutine that waits for the host's chunk and builds it with GenerationType.replace. Prefix on the iterator
    /// factory (runs when the IEnumerator is created, before the state machine exists).
    /// </summary>
    [CriticalPatch]
    [HarmonyPatch(typeof(WorldLoader), "GenerateLevels")]
    internal static class Patch_WorldLoader_GenerateLevels
    {
        private static bool Prefix(WorldLoader __instance, BranchInfo branch, ref GenerationParameters genParams, ref IEnumerator __result)
            => LevelChain.GenerateLevelsPrefix(__instance, branch, ref genParams, ref __result);
    }

    /// <summary>Binds the new level to its id (host) or to the next host entry (client): id, region, subregion.</summary>
    [CriticalPatch]
    [HarmonyPatch(typeof(M_Level), nameof(M_Level.OnSpawn))]
    internal static class Patch_M_Level_OnSpawn
    {
        private static void Prefix(M_Level __instance, ref M_Region r, ref M_Subregion s) => LevelChain.OnSpawnPrefix(__instance, ref r, ref s);
        private static void Postfix(M_Level __instance) => LevelChain.OnSpawnPostfix(__instance);
    }

    /// <summary>Host: record flips. Client: ignore the local rng flip roll, the host flip was applied in OnSpawn.</summary>
    [CriticalPatch]
    [HarmonyPatch(typeof(M_Level), nameof(M_Level.SetFlipped))]
    internal static class Patch_M_Level_SetFlipped
    {
        private static bool Prefix(M_Level __instance) => LevelChain.SetFlippedPrefix(__instance);
        private static void Postfix(M_Level __instance, bool b) => LevelChain.SetFlippedPostfix(__instance, b);
    }

    /// <summary>Client: the level seed (drives every GetSeededRandom inside the level) comes from the host.</summary>
    [CriticalPatch]
    [HarmonyPatch(typeof(M_Level), nameof(M_Level.Initialize))]
    internal static class Patch_M_Level_Initialize
    {
        private static void Prefix(M_Level __instance, ref int seed) => LevelChain.InitializePrefix(__instance, ref seed);
        private static void Postfix(M_Level __instance) => LevelChain.InitializePostfix(__instance);
    }

    /// <summary>
    /// The level-ready hook. GenerateLevels calls LoadHandholds right after the level was instantiated (Awake ran),
    /// spawned (OnSpawn: locators), flipped and positioned, and before it is first activated by the Initialize loop, so
    /// no Start() has run and gameplay cannot have mutated the hierarchy yet: it is identical on every machine.
    /// Indexing only (plus the join anchor pose for the first level of a joiner's world).
    /// </summary>
    [CriticalPatch]
    [HarmonyPatch(typeof(HandholdManager), nameof(HandholdManager.LoadHandholds))]
    internal static class Patch_HandholdManager_LoadHandholds
    {
        private static void Postfix(GameObject g) => LevelChain.LevelHierarchyReady(g);
    }

    /// <summary>A level is destroyed: drop its static ids and LevelSpace registration.</summary>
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

    // While a client builds host entries, pausing/last-level checks inside GenerateLevels must not cut the batch:
    // the host already decided which levels exist (the host's own pausing is reflected in the chunk boundaries).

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

    /// <summary>
    /// World regeneration in place (disk revive / scripted UT_WorldLoaderController). Clients never regenerate on their
    /// own; the host regenerates and its next root chunk carries Reset so clients rebuild the same world.
    /// </summary>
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
            CtLog.Info("[World] host regenerates the world; clients will rebuild from the next chunk");
            return true;
        }
    }

    /// <summary>Clients: hasgeneratedthisrun- flags come from the host's generation (replicated flags), never locally.</summary>
    [HarmonyPatch(typeof(M_Subregion), nameof(M_Subregion.OnGenerateSubregion))]
    internal static class Patch_M_Subregion_OnGenerateSubregion
    {
        private static bool Prefix() => !Net.IsClient;
    }

    /// <summary>Sessions are always treated as custom-seed runs (blocks leaderboards in M_Gamemode.Finish too).</summary>
    [HarmonyPatch(typeof(WorldLoader), nameof(WorldLoader.Initialize))]
    internal static class Patch_WorldLoader_Initialize
    {
        private static void Postfix()
        {
            if (Net.Active) WorldLoader.customSeed = true;
        }
    }
}
