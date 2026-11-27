using System;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.World
{
    // Group transits (GroupTransit.cs). Every patch falls through to vanilla when !Net.Active.

    /// <summary>Same diver body on every machine (vanilla rolls the segments with UnityEngine.Random).</summary>
    [HarmonyPatch(typeof(DEN_HadalDiver), nameof(DEN_HadalDiver.GenerateDiver))]
    internal static class Patch_DEN_HadalDiver_GenerateDiver
    {
        private static void Prefix(DEN_HadalDiver __instance, out UnityEngine.Random.State? __state)
        {
            __state = null;
            if (!GroupTransit.TrySeed(__instance, out int seed)) return;
            __state = UnityEngine.Random.state;
            UnityEngine.Random.InitState(seed);
        }

        private static Exception Finalizer(UnityEngine.Random.State? __state, Exception __exception)
        {
            if (__state.HasValue) UnityEngine.Random.state = __state.Value;
            return __exception;
        }
    }

    [HarmonyPatch(typeof(DEN_HadalDiver), "Start")]
    internal static class Patch_DEN_HadalDiver_Start
    {
        private static void Postfix(DEN_HadalDiver __instance) => GroupTransit.OnDiverStart(__instance);
    }

    /// <summary>Stage "board": the jump zone pulled the local player to the tail.</summary>
    [HarmonyPatch(typeof(DEN_HadalDiver), nameof(DEN_HadalDiver.PullPlayerToTail))]
    internal static class Patch_DEN_HadalDiver_PullPlayerToTail
    {
        private static void Prefix(DEN_HadalDiver __instance) => GroupTransit.OnLocalStage(__instance, GroupTransit.Board);
    }

    /// <summary>Stage "domain": the EnterDomain chain ends with BeginDive.</summary>
    [HarmonyPatch(typeof(DEN_HadalDiver), nameof(DEN_HadalDiver.BeginDive))]
    internal static class Patch_DEN_HadalDiver_BeginDive
    {
        private static void Prefix(DEN_HadalDiver __instance) => GroupTransit.OnLocalStage(__instance, GroupTransit.Domain);
    }

    /// <summary>Stage "exit" (the teleport): every player switches (group scope for BranchSync).</summary>
    [HarmonyPatch(typeof(DEN_HadalDiver), nameof(DEN_HadalDiver.ExitDiver))]
    internal static class Patch_DEN_HadalDiver_ExitDiver
    {
        private static bool Prefix(DEN_HadalDiver __instance, out bool __state)
        {
            __state = false;
            if (!Net.Active) return true;
            __state = true;
            GroupTransit.EnterGroupScope();
            try { return GroupTransit.ExitPrefix(__instance); }
            catch (Exception e) { CtLog.Error("[Transit] exit", e); return true; }
        }

        private static Exception Finalizer(bool __state, Exception __exception)
        {
            if (__state) GroupTransit.ExitGroupScope();
            return __exception;
        }
    }

    /// <summary>
    /// In a session BranchSync switches the players once the branch exists on their machine; this immediate
    /// ChangeBranch(selectedBranch.id) (DEN_HadalDiver exitEvent) would throw on clients (no branch yet) and abort the
    /// rest of the exit.
    /// </summary>
    [HarmonyPatch(typeof(UT_BranchGenerator), nameof(UT_BranchGenerator.MovePlayerIntoBranch))]
    internal static class Patch_UT_BranchGenerator_MovePlayerIntoBranch
    {
        private static bool Prefix() => !Net.Active;
    }

    /// <summary>Player radii on the diver body act on the local player: evaluated against the local player only.</summary>
    [HarmonyPatch(typeof(UT_PlayerTriggerRadius), "FixedUpdate")]
    internal static class Patch_UT_PlayerTriggerRadius_FixedUpdate_Transit
    {
        [HarmonyPriority(Priority.Last)]
        private static bool Prefix(UT_PlayerTriggerRadius __instance)
        {
            if (!Net.Active || !GroupTransit.IsLocalOnlyRadius(__instance)) return true;
            try { GroupTransit.LocalRadiusTick(__instance); }
            catch (Exception e) { CtLog.Error("[Transit] radius", e); }
            return false;
        }
    }
}
