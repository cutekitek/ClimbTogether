using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Events;

namespace ClimbTogether.Game.Entities
{
    /// <summary>
    /// Keeps player-location mass scripts attributed to the player who actually triggered them (see <see cref="MassGate"/>).
    /// <list type="bullet">
    /// <item><b>Player radii.</b> <c>UT_PlayerTriggerRadius.FixedUpdate</c> asks <c>CL_GameManager.PlayerDistance</c>,
    /// which a session answers with the NEAREST LIVING PLAYER (Entities/SpawnCapture). Every machine builds every branch,
    /// so when a client took the Hadal Diver exit shortcut alone, the host's copy of the branch's "Trigger Deathgoo Stop"
    /// radius (Campaign_Interlude_Diver_To_Nest_Intro_01: SetHeightRelativeToController(-1000), SetActive(false)) fired
    /// on the host for the client and was booked as the host player's own: the host's mass was switched off while it was
    /// chasing the host. Radii whose chain reaches the mass are now evaluated against the local living player only, as in
    /// vanilla; each player's own machine reports theirs.</item>
    /// <item><b>Trigger zones entered by a teammate's proxy.</b> The host ignores such mass calls (the owner reports them),
    /// but vanilla still marked a run-once zone as run, so the local player's own later entry never fired (their
    /// location state was never recorded). Mass zones now ignore proxies altogether.</item>
    /// <item><b>Delayed events.</b> A <c>UT_EventController</c> event with a delay that was started inside a location
    /// chain keeps that player's scope when it fires later.</item>
    /// </list>
    /// </summary>
    internal static class MassScopes
    {
        private static readonly Dictionary<int, bool> _massChain = new Dictionary<int, bool>();
        private static readonly AccessTools.FieldRef<UT_PlayerTriggerRadius, bool> RHasRun = AccessTools.FieldRefAccess<UT_PlayerTriggerRadius, bool>("hasRun");
        private static readonly AccessTools.FieldRef<UT_PlayerTriggerRadius, bool> RInside = AccessTools.FieldRefAccess<UT_PlayerTriggerRadius, bool>("isInside");
        private static readonly Dictionary<UT_EventController.EventContainer, byte> _delayed = new Dictionary<UT_EventController.EventContainer, byte>();

        public static int RadiusLocalTicks, ProxyZoneSkips, DelayedScoped;

        // -------- does a chain reach the mass? --------

        internal static bool ReachesMass(Component c, params UnityEventBase[] events)
        {
            if (c == null) return false;
            int key = c.GetInstanceID();
            if (_massChain.TryGetValue(key, out var v)) return v;
            v = false;
            try { foreach (var ev in events) if (Chain(ev, 0)) { v = true; break; } }
            catch (Exception e) { CtLog.Debug("[Entities] mass chain scan: " + e.Message); }
            _massChain[key] = v;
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
                        // SetActive on a mass object / goo trigger holder
                        if (m == "SetActive" && (go.GetComponentInChildren<DEN_DeathFloor>(true) != null || go.GetComponentInChildren<UT_GooTrigger>(true) != null)) return true;
                        break;
                }
            }
            return false;
        }

        internal static void Clear() { _massChain.Clear(); _delayed.Clear(); }

        // -------- radii --------

        /// <summary>Prefix: mass radii tick against the local living player only. False = vanilla skipped (handled).</summary>
        internal static bool RadiusPrefix(UT_PlayerTriggerRadius pr)
        {
            if (!Net.Active || pr == null || !ReachesMass(pr, pr.enterEvent, pr.exitEvent)) return true;
            if (!ClimbTogether.Game.Interact.Doors.RadiusMayRun(pr)) return false;   // a host-gated door radius
            if ((pr.runOnce && RHasRun(pr)) || CL_GameManager.gMan == null) return false;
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
                RHasRun(pr) = true;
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

        // -------- zones --------

        /// <summary>Prefix (Priority.Last): a teammate's proxy never runs a mass zone here (the owner reports it).</summary>
        internal static bool ZonePrefix(UT_TriggerZone tz, Collider other, bool enter)
        {
            if (!Net.Active || tz == null || other == null) return true;
            byte peer = MassGate.PeerOf(other);
            if (peer == NetConst.InvalidPeer || peer == Net.LocalPeer) return true;
            if (!ReachesMass(tz, tz.onEnter, tz.onExit)) return true;
            ProxyZoneSkips++;
            return false;
        }

        // -------- delayed UT_EventController events --------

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
