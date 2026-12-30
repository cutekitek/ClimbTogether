using System;
using System.Collections.Generic;
using ClimbTogether.Game.Interact;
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
        private static readonly System.Action<UnityEvent> InvokeScoped = Invoke;
        private static UT_PlayerTriggerRadius _radius;
        private static readonly Dictionary<UT_EventController.EventContainer, (byte peer, MassSource source, MassEventFlags flags)> _delayed =
            new Dictionary<UT_EventController.EventContainer, (byte, MassSource, MassEventFlags)>();

        internal sealed class TimerOwner
        {
            public byte Peer;
            public MassSource Source;
            public MassEventFlags Flags;
            public bool Repeats, Sent;
        }

        private static readonly Dictionary<UT_Timer, TimerOwner> _timers = new Dictionary<UT_Timer, TimerOwner>();
        private static readonly Dictionary<int, (Component owner, MassEventFlags flags)> _zoneFlags = new Dictionary<int, (Component, MassEventFlags)>();
        private static readonly List<UT_Timer> _deadTimers = new List<UT_Timer>();
        private static readonly string[] TrapNames = { "FailuretoAscend", "LockedOut" };

        public static int RadiusLocalTicks, ProxyZoneSkips, DelayedScoped, TimersScoped, TimersStopped;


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

        internal static MassEventFlags FlagsOf(UT_TriggerZone tz)
        {
            if (tz == null) return MassEventFlags.None;
            int key = tz.GetInstanceID();
            if (_zoneFlags.TryGetValue(key, out var hit)) return hit.flags;
            var flags = MassEventFlags.None;
            try
            {
                foreach (var name in TrapNames) if (tz.name.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0) flags |= MassEventFlags.Trap;
                if (Slows(tz.onEnter, tz.onExit)) flags |= MassEventFlags.Paired;
                if (IsShortcut(tz.onEnter, 0) || IsShortcut(tz.onExit, 0)) flags |= MassEventFlags.Shortcut;
            }
            catch (Exception e) { CtLog.Debug("[Entities] mass zone scan: " + e.Message); }
            _zoneFlags[key] = (tz, flags);
            return flags;
        }

        private static bool Slows(UnityEventBase enter, UnityEventBase exit) =>
            SpeedIn(enter, out float slow, out bool level) && SpeedIn(exit, out float back, out bool sameLevel) && level == sameLevel && slow < back;

        private static bool SpeedIn(UnityEventBase ev, out float value, out bool level)
        {
            value = 0f; level = false;
            if (ev == null) return false;
            for (int i = 0; i < ev.GetPersistentEventCount(); i++)
            {
                var target = ev.GetPersistentTarget(i);
                string m = ev.GetPersistentMethodName(i);
                level = target is M_Level && m == nameof(M_Level.SetMassSpeedMult);
                if (!level && !(target is UT_GooController && m == nameof(UT_GooController.SetSpeedMult))) continue;
                value = UnityEventArgs.Float(ev, i);
                return !float.IsNaN(value);
            }
            return false;
        }

        private static bool IsShortcut(UnityEventBase ev, int depth)
        {
            if (ev == null || depth > 4) return false;
            for (int i = 0; i < ev.GetPersistentEventCount(); i++)
            {
                var target = ev.GetPersistentTarget(i);
                if (target is UT_BranchGenerator || target is ENV_WarpFissure || target is UT_WorldLoaderController) return true;
                if (target == null) continue;
                foreach (var sub in CloserRules.Relayed(ev, i, target, ev.GetPersistentMethodName(i) ?? "", CloserRules.Rules.Current))
                    if (IsShortcut(sub, depth + 1)) return true;
            }
            return false;
        }

        internal static bool EnterZone(UT_TriggerZone tz, Collider other, bool enter)
        {
            if (!Net.Active || tz == null) return false;
            byte peer = MassGate.PeerOf(other);
            if (peer == NetConst.InvalidPeer) return false;
            var flags = FlagsOf(tz);
            if ((flags & MassEventFlags.Trap) != 0 && !Matches(tz, other)) flags = MassEventFlags.None;
            return MassGate.EnterLocation(peer, tz, flags | (enter ? MassEventFlags.Enter : MassEventFlags.Exit));
        }

        private static bool Matches(UT_TriggerZone tz, Collider other)
        {
            var tagger = other.GetComponent<ObjectTagger>();
            return tagger != null && tz.entityTags != null && tagger.HasTagInList(tz.entityTags) &&
                   (tz.ignoreTags == null || tz.ignoreTags.Length == 0 || !tagger.HasTagInList(tz.ignoreTags));
        }


        internal static void BeforeTimerPlay(UT_Timer t)
        {
            if (!Net.Active || t == null) return;
            if (!MassGate.InLocation) { _timers.Remove(t); return; }
            if (_timers.TryGetValue(t, out var own) && MassGate.LocationTimer == own) return;
            if (!TimerReachesMass(t)) return;
            _timers[t] = new TimerOwner { Peer = MassGate.LocationPeer, Source = MassGate.LocationSource, Flags = MassGate.LocationFlags, Repeats = t.repeat };
        }

        private static bool TimerReachesMass(UT_Timer t)
        {
            if (Chain(t.endEvent, 0)) return true;
            if (t.otherEvents != null) foreach (var e in t.otherEvents) if (e != null && Chain(e.timeEvent, 0)) return true;
            return false;
        }

        internal static bool BeforeTimerUpdate(UT_Timer t)
        {
            if (_timers.Count == 0 || !_timers.TryGetValue(t, out var owner)) return false;
            TimersScoped++;
            return MassGate.EnterTimer(owner);
        }

        internal static void StopTimersOf(byte peer)
        {
            if (_timers.Count == 0) return;
            _deadTimers.Clear();
            foreach (var kv in _timers) if (kv.Key == null || (kv.Value.Peer == peer && kv.Value.Repeats)) _deadTimers.Add(kv.Key);
            foreach (var t in _deadTimers)
            {
                _timers.Remove(t);
                if (t == null) continue;
                t.Stop();
                TimersStopped++;
                CtLog.Info($"[Entities] mass timer '{t.name}' stopped: #{peer} died inside its zone");
            }
            _deadTimers.Clear();
        }

        internal static void Clear() { _massChain.Clear(); _delayed.Clear(); _timers.Clear(); _zoneFlags.Clear(); }

        internal static void Prune()
        {
            _gone.Clear();
            foreach (var kv in _massChain) if (kv.Value.owner == null) _gone.Add(kv.Key);
            foreach (var k in _gone) _massChain.Remove(k);
            _gone.Clear();
            foreach (var kv in _zoneFlags) if (kv.Value.owner == null) _gone.Add(kv.Key);
            foreach (var k in _gone) _zoneFlags.Remove(k);
            _gone.Clear();
            _deadTimers.Clear();
            foreach (var t in _timers.Keys) if (t == null) _deadTimers.Add(t);
            foreach (var t in _deadTimers) _timers.Remove(t);
            _deadTimers.Clear();
        }


        internal static bool RadiusPrefix(UT_PlayerTriggerRadius pr)
        {
            if (!Net.Active || pr == null || !ReachesMass(pr, pr.enterEvent, pr.exitEvent)) return true;
            if (!ClimbTogether.Game.Interact.Doors.RadiusMayRun(pr)) return false;
            if ((pr.runOnce && GameFields.TriggerRadiusHasRun(pr)) || CL_GameManager.gMan == null) return false;
            var me = ENT_Player.GetPlayer();
            var local = PlayerRegistry.Local;
            bool alive = me != null && !me.dead && (local == null || local.Alive);
            RadiusLocalTicks++;
            _radius = pr;
            if (GameFields.StepLocalRadius(pr, alive, alive ? me.transform.position : default, InvokeScoped))
                CtLog.Debug($"[Entities] mass radius '{pr.name}' fired for the local player");
            return false;
        }

        private static void Invoke(UnityEvent ev)
        {
            var flags = _radius != null && ev == _radius.exitEvent ? MassEventFlags.Exit : MassEventFlags.Enter;
            bool scoped = MassGate.EnterLocation(Net.LocalPeer, _radius, flags);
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
            _delayed[c] = (MassGate.LocationPeer, MassGate.LocationSource, MassGate.LocationFlags);
        }

        internal static bool BeforeActivate(UT_EventController.EventContainer c)
        {
            if (c == null || !_delayed.TryGetValue(c, out var from)) return false;
            _delayed.Remove(c);
            if (MassGate.InLocation) return false;
            DelayedScoped++;
            return MassGate.ReenterLocation(from.peer, from.source, from.flags);
        }

        public static string Describe() => $"scopes radiusLocal {RadiusLocalTicks} proxyZoneSkips {ProxyZoneSkips} delayed {DelayedScoped} timers {_timers.Count} timersStopped {TimersStopped}";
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

    [HarmonyPatch(typeof(UT_Timer), nameof(UT_Timer.Play))]
    internal static class Patch_MassScope_TimerPlay
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(UT_Timer __instance) => MassScopes.BeforeTimerPlay(__instance);
    }

    [HarmonyPatch(typeof(UT_Timer), "Update")]
    internal static class Patch_MassScope_TimerUpdate
    {
        private static void Prefix(UT_Timer __instance, out bool __state)
        {
            MassGate.TimerDepth++;
            __state = Net.Active && MassScopes.BeforeTimerUpdate(__instance);
        }

        private static Exception Finalizer(bool __state, Exception __exception)
        {
            MassGate.TimerDepth--;
            if (__state) MassGate.ExitLocation();
            return __exception;
        }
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
