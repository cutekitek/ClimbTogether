using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Events;

namespace ClimbTogether.Game.Entities
{
    internal static class MassScopes
    {
        private static readonly Dictionary<int, (Component owner, bool reaches)> _massChain = new Dictionary<int, (Component, bool)>();
        private static readonly List<int> _gone = new List<int>();
        private static readonly AccessTools.FieldRef<UT_PlayerTriggerRadius, bool> RInside = AccessTools.FieldRefAccess<UT_PlayerTriggerRadius, bool>("isInside");
        private static readonly Dictionary<UT_EventController.EventContainer, byte> _delayed = new Dictionary<UT_EventController.EventContainer, byte>();

        public static int RadiusLocalTicks, ProxyZoneSkips, DelayedScoped;


        internal static bool ReachesMass(Component c, params UnityEventBase[] events)
        {
            if (c == null) return false;
            int key = c.GetInstanceID();
            if (_massChain.TryGetValue(key, out var hit)) return hit.reaches;
            bool v = false;
            try { foreach (var ev in events) if (Chain(ev, 0)) { v = true; break; } }
            catch (Exception e) { CtLog.Debug("[Entities] mass chain scan: " + e.Message); }
            _massChain[key] = (c, v);
            return v;
        }

        private static bool Chain(UnityEventBase ev, int depth)
        {
            if (ev == null || depth > 4) return false;
            for (int i = 0; i < ev.GetPersistentEventCount(); i++)
            {
                var target = ev.GetPersistentTarget(i);
                string m = ev.GetPersistentMethodName(i) ?? "";
                switch (target)
                {
                    case null: break;
                    case UT_GooController _: case DEN_DeathFloor _: case UT_GooTakeover _: return true;
                    case M_Level lvl:
                        if (m == "SetMassSpeedMult") return true;
                        if ((m == "SetLoadState" || m == "PlayLoadState") && lvl.loadStates != null)
                            foreach (var ls in lvl.loadStates) if (ls != null && Chain(ls.stateEvent, depth + 1)) return true;
                        break;
                    case UT_GooTrigger gt:
                        if (m == "Check" && Chain(gt.outputEvent, depth + 1)) return true;
                        break;
                    case UT_EventController ec:
                        if ((m == "PlayEvent" || m == "PlayAllEvents") && ec.events != null)
                            foreach (var e in ec.events) if (e != null && Chain(e.playEvents, depth + 1)) return true;
                        break;
                    case ENV_WarpFissure wf:
                        if (m == "OnBlinkTeleport" && Chain(wf.onBlinkTeleport, depth + 1)) return true;
                        break;
                    case GameObject go:
                        if (m == "SetActive" && (go.GetComponentInChildren<DEN_DeathFloor>(true) != null || go.GetComponentInChildren<UT_GooTrigger>(true) != null)) return true;
                        break;
                }
            }
            return false;
        }

        internal static void Clear() { _massChain.Clear(); _delayed.Clear(); }

        internal static void Prune()
        {
            _gone.Clear();
            foreach (var kv in _massChain) if (kv.Value.owner == null) _gone.Add(kv.Key);
            foreach (var k in _gone) _massChain.Remove(k);
            _gone.Clear();
        }


        internal static bool RadiusPrefix(UT_PlayerTriggerRadius pr)
        {
            if (!Net.Active || pr == null || !ReachesMass(pr, pr.enterEvent, pr.exitEvent)) return true;
            if (!ClimbTogether.Game.Interact.Doors.RadiusMayRun(pr)) return false;
            if ((pr.runOnce && GameFields.TriggerRadiusHasRun(pr)) || CL_GameManager.gMan == null) return false;
            var me = ENT_Player.GetPlayer();
            var local = PlayerRegistry.Local;
            bool alive = me != null && !me.dead && (local == null || local.Alive);
            float d = alive ? Vector3.Distance(me.transform.position, pr.transform.position) : float.PositiveInfinity;
            RadiusLocalTicks++;
            if (d > pr.playerVicinity)
            {
                if (RInside(pr)) { RInside(pr) = false; Invoke(pr.exitEvent); }
            }
            else if (!RInside(pr))
            {
                RInside(pr) = true;
                GameFields.TriggerRadiusHasRun(pr) = true;
                CtLog.Debug($"[Entities] mass radius '{pr.name}' fired for the local player");
                Invoke(pr.enterEvent);
            }
            return false;
        }

        private static void Invoke(UnityEvent ev)
        {
            bool scoped = MassGate.EnterLocation(Net.LocalPeer);
            try { ev?.Invoke(); }
            finally { if (scoped) MassGate.ExitLocation(); }
        }


        internal static bool ZonePrefix(UT_TriggerZone tz, Collider other, bool enter)
        {
            if (!Net.Active || tz == null || other == null) return true;
            byte peer = MassGate.PeerOf(other);
            if (peer == NetConst.InvalidPeer || peer == Net.LocalPeer) return true;
            if (!ReachesMass(tz, tz.onEnter, tz.onExit)) return true;
            ProxyZoneSkips++;
            return false;
        }


        internal static void BeforePlay(UT_EventController.EventContainer c)
        {
            if (c == null || c.delay <= 0f || !MassGate.InLocation) return;
            _delayed[c] = MassGate.LocationPeer;
        }

        internal static bool BeforeActivate(UT_EventController.EventContainer c)
        {
            if (c == null || !_delayed.TryGetValue(c, out var peer)) return false;
            _delayed.Remove(c);
            if (MassGate.InLocation) return false;
            DelayedScoped++;
            return MassGate.EnterLocation(peer);
        }

        public static string Describe() => $"scopes radiusLocal {RadiusLocalTicks} proxyZoneSkips {ProxyZoneSkips} delayed {DelayedScoped}";
    }

    [HarmonyPatch(typeof(UT_PlayerTriggerRadius), "FixedUpdate")]
    internal static class Patch_MassScope_RadiusLocal
    {
        [HarmonyPriority(Priority.Low)]
        private static bool Prefix(UT_PlayerTriggerRadius __instance) => MassScopes.RadiusPrefix(__instance);
    }

    [HarmonyPatch(typeof(UT_TriggerZone), "OnTriggerEnter")]
    internal static class Patch_MassScope_ZoneProxyEnter
    {
        [HarmonyPriority(Priority.Last)]
        private static bool Prefix(UT_TriggerZone __instance, Collider other) => MassScopes.ZonePrefix(__instance, other, true);
    }

    [HarmonyPatch(typeof(UT_TriggerZone), "OnTriggerExit")]
    internal static class Patch_MassScope_ZoneProxyExit
    {
        [HarmonyPriority(Priority.Last)]
        private static bool Prefix(UT_TriggerZone __instance, Collider other) => MassScopes.ZonePrefix(__instance, other, false);
    }

    [HarmonyPatch(typeof(UT_EventController.EventContainer), nameof(UT_EventController.EventContainer.Play))]
    internal static class Patch_MassScope_EventPlay
    {
        private static void Prefix(UT_EventController.EventContainer __instance) { if (Net.Active) MassScopes.BeforePlay(__instance); }
    }

    [HarmonyPatch(typeof(UT_EventController.EventContainer), "Activate")]
    internal static class Patch_MassScope_EventActivate
    {
        private static void Prefix(UT_EventController.EventContainer __instance, out bool __state) => __state = Net.Active && MassScopes.BeforeActivate(__instance);
        private static Exception Finalizer(bool __state, Exception __exception) { if (__state) MassGate.ExitLocation(); return __exception; }
    }
}
