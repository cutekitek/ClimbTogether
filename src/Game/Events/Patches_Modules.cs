using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Events
{
    // SessionEventModule_* classification (full table with reasons: README.md in this folder).
    //   Presentation (P): run on every peer from the started clone; only silenced during a join/resync catch-up.
    //   Authoritative (A): run on the host only; their world effects are replicated (spawns → SpawnRouting, locator
    //     SetActive → EvLocatorActiveMsg, flags → CL_GameManager.SetGameFlag on the host [WS-C replicates], stops /
    //     chained starts → event messages, triggers → EvModulesTriggeredMsg).
    //   Containers (C): ModuleSequencer, SendMessageToModules run everywhere; whatever they add or message is guarded
    //     by the target module's own class.
    // Stop modules (StopEventAfterTime, StopThisEvent) additionally rely on the client StopEvent gate.

    // ============================================================ authoritative: area / look triggers
    [HarmonyPatch(typeof(SessionEventModule_StopEventAfterExit), nameof(SessionEventModule_StopEventAfterExit.Update))]
    internal static class Mod_StopEventAfterExit_Patch
    {
        /// <summary>Host: stop only when NO living player is left in the start region/subregion/level.</summary>
        private static bool Prefix(SessionEventModule_StopEventAfterExit __instance)
        {
            if (!Net.Active) return true;
            if (Net.IsClient) return false;
            var se = EventsRuntime.EventOf(__instance);
            if (se == null) return false;
            var anyIn = EventsHost.AnyPlayerInStartArea(se, (int)__instance.exitEvent);
            if (anyIn == null) return true;           // nobody's level known: vanilla (host player)
            if (anyIn == false) se.StopEvent();
            return false;
        }
    }

    [HarmonyPatch(typeof(SessionEventModule_AddModuleAfterTrigger), nameof(SessionEventModule_AddModuleAfterTrigger.Update))]
    internal static class Mod_AddModuleAfterTrigger_Patch
    {
        private static readonly HashSet<SessionEventModule> _sent = new HashSet<SessionEventModule>();
        internal static void Reset() => _sent.Clear();

        /// <summary>Host: trigger once no living player is left in the start area; clients wait for the host.</summary>
        private static bool Prefix(SessionEventModule_AddModuleAfterTrigger __instance)
        {
            if (!Net.Active) return true;
            if (Net.IsClient) return false;
            if (EventsClient.HasTriggered(__instance)) return false;
            var se = EventsRuntime.EventOf(__instance);
            if (se == null) return false;
            var anyIn = EventsHost.AnyPlayerInStartArea(se, (int)__instance.triggerEvent);
            if (anyIn == null) return true;
            if (anyIn == false) EventsClient.InvokeAddModules(__instance);
            return false;
        }

        private static void Postfix(SessionEventModule_AddModuleAfterTrigger __instance)
        {
            if (Net.IsHost && EventsClient.HasTriggered(__instance) && _sent.Add(__instance))
                EventsHost.BroadcastModulesTriggered(__instance);
        }
    }

    [HarmonyPatch(typeof(SessionEventModule_CameraDirectionCheck), nameof(SessionEventModule_CameraDirectionCheck.Update))]
    internal static class Mod_CameraDirectionCheck_Patch
    {
        private static readonly HashSet<SessionEventModule> _sent = new HashSet<SessionEventModule>();
        internal static void Reset() => _sent.Clear();

        // Host camera decides (no remote look direction is replicated); clients add the same modules from the message.
        private static bool Prefix() => !Net.IsClient;

        private static void Postfix(SessionEventModule_CameraDirectionCheck __instance)
        {
            if (Net.IsHost && EventsClient.HasTriggered(__instance) && _sent.Add(__instance))
                EventsHost.BroadcastModulesTriggered(__instance);
        }
    }

    // ============================================================ authoritative: world mutation
    [HarmonyPatch(typeof(SessionEventModule_LocatorSetActive), nameof(SessionEventModule_LocatorSetActive.SetState))]
    internal static class Mod_LocatorSetActive_Patch
    {
        private static bool Prefix() => !Net.IsClient;

        private static void Postfix(SessionEventModule_LocatorSetActive __instance, bool b)
        {
            if (Net.IsHost) EventsWorld.BroadcastLocatorState(__instance.locatorID, b);
        }
    }

    [HarmonyPatch(typeof(SessionEventModule_LocatorRunEvents), nameof(SessionEventModule_LocatorRunEvents.RunEvents))]
    internal static class Mod_LocatorRunEvents_Patch
    {
        // UT_Locator.RunEvent invokes level UnityEvents: host only; the objects they drive replicate themselves.
        private static bool Prefix() => !Net.IsClient;
    }

    [HarmonyPatch(typeof(SessionEventModule_LocatorSpawner), nameof(SessionEventModule_LocatorSpawner.Spawn))]
    internal static class Mod_LocatorSpawner_Patch
    {
        /// <summary>
        /// Host (in a session): same algorithm as vanilla, but around the player whose context started the event
        /// (not always the host), and every instantiated object is announced through SpawnRouting.
        /// </summary>
        private static bool Prefix(SessionEventModule_LocatorSpawner __instance)
        {
            if (!Net.Active) return true;
            if (Net.IsClient) return false;
            var m = __instance;
            var se = EventsRuntime.EventOf(m);
            if (se == null || m.spawnList == null || m.spawnList.Count == 0) return false;
            ref PcgRandom rng = ref CL_EventManager.GetSessionEventRng(se);
            Vector3 playerPos = EventsHost.TriggerPlayerPosition(se);
            var group = UT_Locator.GetLocatorGroup(m.locatorID);
            if (group == null) return false;
            var closest = group.GetClosestLocators(playerPos + m.checkPlayerPositionOffset, m.locatorAmount, onlyActive: false);
            if (closest == null) return false;
            foreach (var loc in closest)
            {
                if (loc == null || Vector3.Distance(loc.transform.position, playerPos) < m.minimumDistanceToPlayer) continue;
                int num = Mathf.FloorToInt(rng.NextRange(m.spawnMin, m.spawnMax));
                for (int i = 0; i < num; i++)
                {
                    var prefab = m.spawnList[rng.NextRange(0, m.spawnList.Count)];
                    if (prefab == null) continue;
                    var go = Object.Instantiate(prefab, loc.transform.position, loc.transform.rotation, loc.transform);
                    SpawnRouting.Announce(go);
                }
                if (m.invokeLocators) loc.RunEvent();
            }
            return false;
        }
    }

    [HarmonyPatch(typeof(SessionEventModule_SetGameFlag), nameof(SessionEventModule_SetGameFlag.Initialize))]
    internal static class Mod_SetGameFlag_Patch
    {
        // Host sets the flag through CL_GameManager.SetGameFlag; WS-C replicates flags.
        private static bool Prefix(SessionEventModule_SetGameFlag __instance, SessionEvent s)
        {
            if (!Net.IsClient) return true;
            if (EventsRuntime.ModuleEvent != null) EventsRuntime.ModuleEvent(__instance) = s;
            return false;
        }
    }

    [HarmonyPatch(typeof(SessionEventModule_StartEvent), nameof(SessionEventModule_StartEvent.Activate))]
    internal static class Mod_StartEvent_Patch
    {
        // The host's chained start arrives as its own EvStartedMsg.
        private static bool Prefix() => !Net.IsClient;
    }

    [HarmonyPatch(typeof(SessionEventModule_StopEventAfterTime), nameof(SessionEventModule_StopEventAfterTime.Update))]
    internal static class Mod_StopEventAfterTime_Patch
    {
        private static bool Prefix() => !Net.IsClient;
    }

    [HarmonyPatch(typeof(SessionEventModule_PrintToConsole), nameof(SessionEventModule_PrintToConsole.Activate))]
    internal static class Mod_PrintToConsole_Patch
    {
        /// <summary>Clients print the messages but never execute the console command (the host does).</summary>
        private static bool Prefix(SessionEventModule_PrintToConsole __instance)
        {
            if (!Net.IsClient) return true;
            if (__instance.consoleMessages != null)
                foreach (var msg in __instance.consoleMessages) CommandConsole.Log(msg);
            return false;
        }
    }

    [HarmonyPatch(typeof(SessionEventModule_Cheatrooms_Jack), nameof(SessionEventModule_Cheatrooms_Jack.Update))]
    internal static class Mod_CheatroomsJack_Patch
    {
        // Host only: its announcement timer uses the event rng and ends with a chaser spawn + "jackkill" flag + stop.
        // Its announcements are mirrored to clients (EvAnnouncementMsg) via the capture depth.
        private static bool Prefix(out bool __state)
        {
            __state = false;
            if (Net.IsClient) return false;
            if (Net.IsHost) { EventsWorld.CaptureAnnouncements++; __state = true; }
            return true;
        }

        private static void Finalizer(bool __state)
        {
            if (__state) EventsWorld.CaptureAnnouncements--;
        }
    }

    // ============================================================ presentation: silenced during join catch-up only
    [HarmonyPatch(typeof(SessionEventModule_TextEvent), nameof(SessionEventModule_TextEvent.Play))]
    internal static class Mod_TextEvent_Silent { private static bool Prefix() => !EventsRuntime.Silent; }

    [HarmonyPatch(typeof(SessionEventModule_FlashVignette), nameof(SessionEventModule_FlashVignette.Play))]
    internal static class Mod_FlashVignette_Silent { private static bool Prefix() => !EventsRuntime.Silent; }

    [HarmonyPatch(typeof(SessionEventModule_PsychicMessage), nameof(SessionEventModule_PsychicMessage.Activate))]
    internal static class Mod_PsychicMessage_Silent { private static bool Prefix() => !EventsRuntime.Silent; }

    [HarmonyPatch(typeof(SessionEventModule_AudioPlayer), nameof(SessionEventModule_AudioPlayer.PlaySound))]
    internal static class Mod_AudioPlayer_Silent { private static bool Prefix() => !EventsRuntime.Silent; }

    [HarmonyPatch(typeof(SessionEventModule_BasicControls), nameof(SessionEventModule_BasicControls.Initialize))]
    internal static class Mod_BasicControls_Silent
    {
        private static bool Prefix(SessionEventModule_BasicControls __instance, SessionEvent s)
        {
            if (!EventsRuntime.Silent) return true;
            if (EventsRuntime.ModuleEvent != null) EventsRuntime.ModuleEvent(__instance) = s; // skip only the camera shake
            return false;
        }
    }
}
