using System;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    // Every patch falls through to vanilla when !Net.Active (checked inside the helpers).

    // ======================= doors =======================

    [HarmonyPatch(typeof(UT_Door), nameof(UT_Door.Initialize))]
    internal static class Patch_UT_Door_Initialize
    {
        // Start-time Open()/Close() set up the prefab state on every peer: never blocked, never recorded.
        private static void Prefix() => Doors.EnterInit();

        private static Exception Finalizer(Exception __exception)
        {
            Doors.ExitInit();
            return __exception;
        }
    }

    [HarmonyPatch(typeof(UT_Door), nameof(UT_Door.Open))]
    internal static class Patch_UT_Door_Open
    {
        private static bool Prefix(UT_Door __instance) => Doors.BeforeOpen(__instance);
        private static void Postfix(UT_Door __instance) { if (Net.IsHost) Doors.AfterChange(__instance); }
    }

    [HarmonyPatch(typeof(UT_Door), nameof(UT_Door.Close))]
    internal static class Patch_UT_Door_Close
    {
        private static bool Prefix(UT_Door __instance) => Doors.BeforeClose(__instance);
        private static void Postfix(UT_Door __instance) { if (Net.IsHost) Doors.AfterChange(__instance); }
    }

    [HarmonyPatch(typeof(UT_Door), nameof(UT_Door.SetLocked))]
    internal static class Patch_UT_Door_SetLocked
    {
        private static void Postfix(UT_Door __instance) { if (Net.IsHost) Doors.AfterChange(__instance); }
    }

    // ======================= gated player trigger zones =======================

    [HarmonyPatch(typeof(UT_TriggerZone), "OnTriggerEnter")]
    internal static class Patch_UT_TriggerZone_OnTriggerEnter
    {
        private static bool Prefix(UT_TriggerZone __instance, Collider other, out bool __state)
        {
            bool vanilla;
            try { vanilla = Doors.ZoneTrigger(__instance, other, true); }
            catch (Exception e) { CtLog.Error("[Doors] zone enter", e); vanilla = true; }
            __state = vanilla && Net.Active;          // a vanilla player-trigger chain may open doors (DoorRequest)
            if (__state) Doors.EnterPlayerTrigger();
            return vanilla;
        }

        private static Exception Finalizer(bool __state, Exception __exception)
        {
            if (__state) Doors.ExitPlayerTrigger();
            return __exception;
        }
    }

    [HarmonyPatch(typeof(UT_TriggerZone), "OnTriggerExit")]
    internal static class Patch_UT_TriggerZone_OnTriggerExit
    {
        private static bool Prefix(UT_TriggerZone __instance, Collider other, out bool __state)
        {
            bool vanilla;
            try { vanilla = Doors.ZoneTrigger(__instance, other, false); }
            catch (Exception e) { CtLog.Error("[Doors] zone exit", e); vanilla = true; }
            __state = vanilla && Net.Active;          // a vanilla player-trigger chain may open doors (DoorRequest)
            if (__state) Doors.EnterPlayerTrigger();
            return vanilla;
        }

        private static Exception Finalizer(bool __state, Exception __exception)
        {
            if (__state) Doors.ExitPlayerTrigger();
            return __exception;
        }
    }

    [HarmonyPatch(typeof(UT_PlayerTriggerRadius), "FixedUpdate")]
    internal static class Patch_UT_PlayerTriggerRadius_FixedUpdate
    {
        private static bool Prefix(UT_PlayerTriggerRadius __instance, out bool __state)
        {
            bool vanilla = Doors.RadiusMayRun(__instance);
            __state = vanilla && Net.Active;
            if (__state) Doors.EnterPlayerTrigger();
            return vanilla;
        }

        private static Exception Finalizer(bool __state, Exception __exception)
        {
            if (__state) Doors.ExitPlayerTrigger();
            return __exception;
        }
    }
}
