using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;

namespace ClimbTogether.Game.Events
{

    [HarmonyPatch(typeof(CL_EventManager), nameof(CL_EventManager.CheckEventList))]
    [CriticalPatch]
    internal static class CL_EventManager_CheckEventList_Patch
    {
        private static bool Prefix(ref List<SessionEvent> __result)
        {
            if (!Net.IsClient) return true;
            __result = null;
            return false;
        }
    }

    [HarmonyPatch(typeof(CL_EventManager), nameof(CL_EventManager.EnterLevel))]
    internal static class CL_EventManager_EnterLevel_Patch
    {
        private static bool Prefix(M_Level level)
        {
            if (!Net.IsHost || level == null) return true;
            if (EventsHost.MarkVisited(level)) return true;
            CL_EventManager.currentLevel = level;
            CL_EventManager.currentRegion = level.region;
            CL_EventManager.currentSubregion = level.subRegion;
            return false;
        }
    }

    [HarmonyPatch(typeof(CL_EventManager), nameof(CL_EventManager.StartEvent))]
    internal static class CL_EventManager_StartEvent_Patch
    {
        private static bool Prefix(SessionEvent sessionEvent)
        {
            if (!Net.Active || sessionEvent == null) return true;
            if (Net.IsClient)
            {
                if (EventsRuntime.AllowStartOf != null && EventsRuntime.AllowStartOf == sessionEvent)
                {
                    EventsRuntime.AllowStartOf = null;
                    return !EventsRuntime.IsLive(sessionEvent.id);
                }
                EventsClient.RequestStart(sessionEvent);
                return false;
            }
            if (EventsRuntime.IsLive(sessionEvent.id)) { CtLog.Debug("Events: '" + sessionEvent.id + "' already running"); return false; }
            return true;
        }
    }

    [HarmonyPatch(typeof(SessionEvent), nameof(SessionEvent.StartEvent))]
    internal static class SessionEvent_StartEvent_Patch
    {
        private static void Prefix(SessionEvent __instance, M_Level curLevel)
        {
            if (Net.IsHost) EventsHost.BroadcastStart(__instance, curLevel);
        }
    }

    [HarmonyPatch(typeof(SessionEvent), nameof(SessionEvent.StopEvent))]
    internal static class SessionEvent_StopEvent_Patch
    {
        private static bool Prefix(SessionEvent __instance, out bool __state)
        {
            __state = false;
            if (!Net.Active) return true;
            if (Net.IsClient) return EventsRuntime.AllowStop > 0;
            if (__instance.id != null) __state = EventsHost.Stopping.Add(__instance.id);
            return true;
        }

        private static void Finalizer(SessionEvent __instance, bool __state)
        {
            if (__state) EventsHost.Stopping.Remove(__instance.id);
        }
    }

    [HarmonyPatch(typeof(CL_EventManager), nameof(CL_EventManager.RemoveEvent))]
    internal static class CL_EventManager_RemoveEvent_Patch
    {
        private static bool Prefix(string id, out bool __state)
        {
            __state = false;
            if (!Net.Active) return true;
            if (Net.IsClient && EventsRuntime.AllowStop <= 0) return false;
            __state = EventsRuntime.IsLive(id);
            return true;
        }

        private static void Postfix(string id, bool __state)
        {
            if (!__state) return;
            if (Net.IsHost) EventsHost.BroadcastStop(id);
            else EventsRuntime.Live.Remove(id);
        }
    }

    [HarmonyPatch(typeof(CL_EventManager), nameof(CL_EventManager.StopAllEvents))]
    internal static class CL_EventManager_StopAllEvents_Patch
    {
        private static bool Prefix(out bool __state)
        {
            __state = false;
            if (!Net.Active) return true;
            if (Net.IsClient) return EventsRuntime.AllowStop > 0;
            EventsHost.InStopAll++;
            __state = true;
            return true;
        }

        private static void Finalizer(bool __state)
        {
            if (!__state) return;
            EventsHost.InStopAll--;
            EventsHost.BroadcastStopAll();
        }
    }

    [HarmonyPatch(typeof(SessionEvent), nameof(SessionEvent.UpdateEvent))]
    internal static class SessionEvent_UpdateEvent_Patch
    {
        private static void Prefix(SessionEvent __instance, out bool __state)
        {
            __state = EventsRuntime.SilentFirstUpdate.Count > 0 && EventsRuntime.SilentFirstUpdate.Remove(__instance);
            if (__state) EventsRuntime.SilentDepth++;
        }

        private static void Finalizer(bool __state)
        {
            if (__state) EventsRuntime.SilentDepth--;
        }
    }
}
