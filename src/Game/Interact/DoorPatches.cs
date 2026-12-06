using System;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{


    [HarmonyPatch(typeof(UT_Door), nameof(UT_Door.Initialize))]
    internal static class Patch_UT_Door_Initialize
    {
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


    internal static class ZonePatchHelper
    {
        public static bool Prefix(UT_TriggerZone zone, Collider other, bool enter, out int state)
        {
            bool vanilla;
            try { vanilla = Doors.ZoneTrigger(zone, other, enter); }
            catch (Exception e) { CtLog.Error("[Doors] zone " + (enter ? "enter" : "exit"), e); vanilla = true; }
            state = 0;
            if (vanilla && Net.Active)
            {
                state |= 1;
                Doors.EnterPlayerTrigger();
                if (TriggerActor.Push(TriggerActor.PeerOf(other), zone != null ? zone.transform : null)) state |= 2;
                try { ZoneRelay.BeforeVanilla(zone, other, enter); }
                catch (Exception e) { CtLog.Debug("[ZoneRelay] report: " + e.Message); }
            }
            return vanilla;
        }

        public static Exception Finalizer(int state, Exception ex)
        {
            if ((state & 1) != 0) Doors.ExitPlayerTrigger();
            if ((state & 2) != 0) TriggerActor.Pop();
            return ex;
        }
    }

    [HarmonyPatch(typeof(UT_TriggerZone), "OnTriggerEnter")]
    internal static class Patch_UT_TriggerZone_OnTriggerEnter
    {
        private static bool Prefix(UT_TriggerZone __instance, Collider other, out int __state) => ZonePatchHelper.Prefix(__instance, other, true, out __state);
        private static Exception Finalizer(int __state, Exception __exception) => ZonePatchHelper.Finalizer(__state, __exception);
    }

    [HarmonyPatch(typeof(UT_TriggerZone), "OnTriggerExit")]
    internal static class Patch_UT_TriggerZone_OnTriggerExit
    {
        private static bool Prefix(UT_TriggerZone __instance, Collider other, out int __state) => ZonePatchHelper.Prefix(__instance, other, false, out __state);
        private static Exception Finalizer(int __state, Exception __exception) => ZonePatchHelper.Finalizer(__state, __exception);
    }

    [HarmonyPatch(typeof(UT_PlayerTriggerRadius), "FixedUpdate")]
    internal static class Patch_UT_PlayerTriggerRadius_FixedUpdate
    {
        private static bool Prefix(UT_PlayerTriggerRadius __instance, out int __state)
        {
            bool vanilla = Doors.RadiusMayRun(__instance);
            __state = 0;
            if (vanilla && Net.Active)
            {
                __state |= 1;
                Doors.EnterPlayerTrigger();
                if (TriggerActor.Push(Net.LocalPeer, __instance.transform, remember: false)) __state |= 2;
            }
            return vanilla;
        }

        private static Exception Finalizer(int __state, Exception __exception) => ZonePatchHelper.Finalizer(__state, __exception);
    }
}
