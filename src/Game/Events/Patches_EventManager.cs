using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;

namespace ClimbTogether.Game.Events
{
    // CL_EventManager / SessionEvent choke points. Every patch falls through to vanilla when !Net.Active.
    //
    // Start paths (all end in the clone's SessionEvent.StartEvent, which is where the host broadcasts):
    //   CheckEventList (rolls; EnterLevel + Update)        → host only, clients return null.
    //   CL_EventManager.StartEvent (forced: StartEvent module, UT_SessionEventController, SimpleModule_StartSessionEvent,
    //     ENV_RhoAltar.Trade, console)                      → host; a client turns it into an EvStartRequest.
    // Stop paths: SessionEvent.StopEvent → RemoveEvent; SimpleModule_StartSessionEvent.Deactivate → RemoveEvent;
    //   StopAllEvents (revive path [WS-D suppresses it in sessions], UT_GameStateController.StopAllWorldEvents).
    //   All host only; clients apply them from host messages only.

    [HarmonyPatch(typeof(CL_EventManager), nameof(CL_EventManager.CheckEventList))]
    [CriticalPatch] // without it clients would roll their own events (desync)
    internal static class CL_EventManager_CheckEventList_Patch
    {
        private static bool Prefix(ref List<SessionEvent> __result)
        {
            if (!Net.IsClient) return true;
            __result = null; // callers ignore the result
            return false;
        }
    }

    [HarmonyPatch(typeof(CL_EventManager), nameof(CL_EventManager.EnterLevel))]
    internal static class CL_EventManager_EnterLevel_Patch
    {
        /// <summary>Host: roll only on the first entry of a level instance by any player (see EventsHost).</summary>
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
                    EventsRuntime.AllowStartOf = null; // one start per applied message (nested starts stay blocked)
                    return !EventsRuntime.IsLive(sessionEvent.id);
                }
                EventsClient.RequestStart(sessionEvent);
                return false;
            }
            // Host: vanilla throws on a duplicate id (Dictionary.Add) – in a session two players can trigger the same script.
            if (EventsRuntime.IsLive(sessionEvent.id)) { CtLog.Debug("Events: '" + sessionEvent.id + "' already running"); return false; }
            return true;
        }
    }

    [HarmonyPatch(typeof(SessionEvent), nameof(SessionEvent.StartEvent))]
    internal static class SessionEvent_StartEvent_Patch
    {
        // Prefix (not postfix): modules may stop the event or start chained events inside StartEvent, and those
        // messages must reach clients after this start.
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
            // Clients: a local StopAllEvents (e.g. a level script, or a revive path that slipped through) would desync
            // the shared event set – only the host decides.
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
        // First update of an event that was started in progress (join/resync) runs silently: timers were advanced,
        // so every past announcement/text would otherwise fire in this frame.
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
