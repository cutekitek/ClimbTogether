using System;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    public static class MassLevels
    {
        internal static bool BeforeSet(M_Level lvl, float f)
        {
            if (!Net.Active || lvl == null || float.IsNaN(f) || float.IsInfinity(f)) return true;
            ushort id = GameLevels.IdOf(lvl);
            if (id == LevelSpace.NoLevel) return true;
            return MassGate.Local(MassCmd.SetLevelMult, f, id) || Net.IsClient;
        }

        public static float For(M_Level lvl)
        {
            if (lvl == null) return 1f;
            return Net.IsHost ? MassTeam.Plan.LevelMult(GameLevels.IdOf(lvl), lvl.massSpeedMult) : lvl.massSpeedMult;
        }
    }

    [HarmonyPatch(typeof(M_Level), nameof(M_Level.SetMassSpeedMult))]
    internal static class Patch_M_Level_SetMassSpeedMult
    {
        private static bool Prefix(M_Level __instance, float f) => MassLevels.BeforeSet(__instance, f);
    }

    [HarmonyPatch(typeof(UT_TriggerZone), "OnTriggerEnter")]
    internal static class Patch_MassScope_TriggerEnter
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(UT_TriggerZone __instance, Collider other, out bool __state) => __state = MassScopes.EnterZone(__instance, other, true);
        private static Exception Finalizer(bool __state, Exception __exception) { if (__state) MassGate.ExitLocation(); return __exception; }
    }

    [HarmonyPatch(typeof(UT_TriggerZone), "OnTriggerExit")]
    internal static class Patch_MassScope_TriggerExit
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(UT_TriggerZone __instance, Collider other, out bool __state) => __state = MassScopes.EnterZone(__instance, other, false);
        private static Exception Finalizer(bool __state, Exception __exception) { if (__state) MassGate.ExitLocation(); return __exception; }
    }

    [HarmonyPatch(typeof(UT_PlayerTriggerRadius), "FixedUpdate")]
    internal static class Patch_MassScope_PlayerRadius
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(UT_PlayerTriggerRadius __instance, out bool __state) => __state = MassGate.EnterLocation(Net.LocalPeer, __instance, MassEventFlags.None);
        private static Exception Finalizer(bool __state, Exception __exception) { if (__state) MassGate.ExitLocation(); return __exception; }
    }

    [HarmonyPatch(typeof(M_Level), nameof(M_Level.OnEnter))]
    internal static class Patch_MassScope_LevelEnter
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(M_Level __instance, out bool __state) => __state = MassGate.EnterLocation(Net.LocalPeer, __instance, MassEventFlags.None);
        private static Exception Finalizer(bool __state, Exception __exception) { if (__state) MassGate.ExitLocation(); return __exception; }
    }
}
