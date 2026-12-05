using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;

namespace ClimbTogether.Game.Interact
{
    /// <summary>One door / hatch / shutter / gate a switch's chain closes.</summary>
    internal sealed class CloseTarget
    {
        /// <summary>UT_Door, UT_SimpleAnimatorController or Animator.</summary>
        public Component Door;
        /// <summary>The closing call, e.g. "Close()", "SetAnimatorBool(Open:false)", "SetTrigger(Close)".</summary>
        public string Call;
        public string Arg;
        /// <summary>Reached through a timer / delayed group: the close happens seconds after the press.</summary>
        public bool Delayed;
        /// <summary>Longest delay on the way (s), for the close guard window.</summary>
        public float DelaySeconds;

        public string Describe() => $"{Door.GetType().Name}@{(Door != null ? Door.name : "?")}.{Call}{(Delayed ? $" after {DelaySeconds:0.#}s" : "")}";
    }

    /// <summary>
    /// The objects a UnityEvent chain closes (same rules as <see cref="CloserRules"/>, which only answers yes / no):
    /// UT_Door Close / Deactivate / Toggle / ToggleActivated / SetOpenAmount / AddOpenAmount; door-like animator bools
    /// ("Open:false", "close:true"); Animator triggers / bools named close / shut; UT_ActivatableController switches on groups
    /// holding doors (or toggles / controllers that close one). Relays are followed through <see cref="CloserRules.Relayed"/>
    /// (event controllers, toggles, timers, counters, gates, chances...). Level unloads are not closers.
    /// </summary>
    internal static class DoorSwitchTargets
    {
        private static readonly HashSet<string> DoorClose = new HashSet<string> { "Close", "Deactivate", "Toggle", "ToggleActivated", "SetOpenAmount", "AddOpenAmount" };
        private static readonly HashSet<string> ControllerClose = new HashSet<string>
            { "Deactivate", "DeactivateGroups", "DeactivateAllGroups", "SoloActivateGroups", "ToggleGroup", "ToggleAllGroups", "ToggleActivated", "SetGroupState", "SetGroupStates" };

        public static List<CloseTarget> Collect(UnityEventBase ev)
        {
            var list = new List<CloseTarget>();
            try { Walk(ev, 0, false, 0f, list, new HashSet<UnityEventBase>()); }
            catch (Exception e) { CtLog.Info("[DoorSwitch] chain scan: " + e.Message); }
            return list;
        }

        private static void Walk(UnityEventBase ev, int depth, bool delayed, float delay, List<CloseTarget> into, HashSet<UnityEventBase> seen)
        {
            if (ev == null || depth > 7 || !seen.Add(ev)) return;
            int n = ev.GetPersistentEventCount();
            for (int i = 0; i < n; i++)
            {
                var target = ev.GetPersistentTarget(i);
                string m = ev.GetPersistentMethodName(i) ?? "";
                if (target == null) continue;
                switch (target)
                {
                    case UT_Door d:
                        if (DoorClose.Contains(m)) Add(into, d, m + "()", null, delayed, delay);
                        continue;
                    case UT_SimpleAnimatorController sac:
                    {
                        string s = UnityEventArgs.String(ev, i);
                        if (m == "SetAnimatorBool" && Hatches.IsClosingArg(s)) Add(into, sac, $"SetAnimatorBool({s})", s, delayed, delay);
                        continue;
                    }
                    case Animator an:
                    {
                        string s = UnityEventArgs.String(ev, i);
                        if (s != null && (s.IndexOf("close", StringComparison.OrdinalIgnoreCase) >= 0 || s.IndexOf("shut", StringComparison.OrdinalIgnoreCase) >= 0))
                            Add(into, an, $"{m}({s})", s, delayed, delay);
                        continue;
                    }
                    case UT_ActivatableController ac when ControllerClose.Contains(m):
                        Groups(ac, depth, delayed, delay, into, seen);
                        break;   // its own activate / deactivate events are followed below as relays
                }
                if (target is UT_Timer tmr && m == "Play")
                {
                    // endEvent fires `time` (+ startDelay on the first run) after Play; each intermediate event at its own
                    // threshold (seconds before the end, or since the start with isStartingTime): one at ~0 s is immediate
                    float full = Mathf.Max(0f, tmr.time) + Mathf.Max(0f, tmr.startDelay);
                    Walk(tmr.endEvent, depth + 1, delayed || full > 0.5f, delay + full, into, seen);
                    if (tmr.otherEvents != null)
                        foreach (var oe in tmr.otherEvents)
                        {
                            if (oe == null) continue;
                            float at = Mathf.Max(0f, oe.isStartingTime ? oe.time : tmr.time - oe.time);
                            Walk(oe.timeEvent, depth + 1, delayed || at > 0.5f, delay + at, into, seen);
                        }
                    continue;
                }
                bool timer = target is UT_Timer || target is UT_RandomTimer;
                float d2 = delay + (target is UT_Timer tm ? Mathf.Max(0f, tm.time) + Mathf.Max(0f, tm.startDelay) : target is UT_RandomTimer ? 30f : 0f);
                foreach (var sub in CloserRules.Relayed(ev, i, target, m, CloserRules.Rules.Current))
                    Walk(sub, depth + 1, delayed || timer, d2, into, seen);
            }
        }

        private static void Groups(UT_ActivatableController ac, int depth, bool delayed, float delay, List<CloseTarget> into, HashSet<UnityEventBase> seen)
        {
            if (ac.activatableGroups == null || depth > 7) return;
            foreach (var g in ac.activatableGroups)
            {
                if (g?.activatables == null) continue;
                float gd = g.stateChangeStartDelay + g.perActivateableDelay * g.activatables.Count;
                bool dl = delayed || gd > 0.5f;
                foreach (var go in g.activatables)
                {
                    if (go == null) continue;
                    var d = go.GetComponent<UT_Door>();
                    if (d != null) { Add(into, d, "Deactivate() [group " + g.name + "]", null, dl, delay + gd); continue; }
                    var tg = go.GetComponent<UT_Toggle>();
                    if (tg != null) { Walk(tg.deactivateEvent, depth + 1, dl, delay + gd, into, seen); Walk(tg.activateEvent, depth + 1, dl, delay + gd, into, seen); continue; }
                    var sub = go.GetComponent<UT_ActivatableController>();
                    if (sub != null && sub != ac) Groups(sub, depth + 1, dl, delay + gd, into, seen);
                }
            }
        }

        private static bool NotADoor(string n) =>
            n.IndexOf("Ladder", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("Handhold", StringComparison.OrdinalIgnoreCase) >= 0
            || n.IndexOf("Bollard", StringComparison.OrdinalIgnoreCase) >= 0;

        private static void Add(List<CloseTarget> into, Component door, string call, string arg, bool delayed, float delay)
        {
            // deploy ladders / handhold rigs (an "Open" animator bool) and the Core's climbing bollards (a UT_Door that
            // slides a climbing block out of the wall) are climbing gear, not doors
            if (door == null || NotADoor(door.name)) return;
            foreach (var t in into)
                if (t.Door == door)
                {
                    // the same door reached twice: keep the earliest (an immediate close beats a delayed one)
                    if (t.Delayed && !delayed) { t.Delayed = false; t.Call = call; t.Arg = arg; }
                    if (delayed) t.DelaySeconds = Mathf.Max(t.DelaySeconds, delay);
                    return;
                }
            into.Add(new CloseTarget { Door = door, Call = call, Arg = arg, Delayed = delayed, DelaySeconds = delayed ? delay : 0f });
        }

        /// <summary>
        /// Would firing this target close something right now? A door that is already closed, or an animator bool
        /// already in the closed position, is not closed again (pressing such a switch opens or does nothing: never gated).
        /// </summary>
        public static bool WouldClose(CloseTarget t)
        {
            switch (t.Door)
            {
                case UT_Door d:
                    if (t.Call.StartsWith("SetOpenAmount") || t.Call.StartsWith("AddOpenAmount")) return true;
                    return d.IsOpen();
                case UT_SimpleAnimatorController sac:
                {
                    if (!Hatches.TryParseDoorBool(t.Arg, out var name, out var value)) return true;
                    var an = sac.GetComponent<Animator>();
                    if (an == null || !an.isActiveAndEnabled || an.runtimeAnimatorController == null) return true;
                    foreach (var p in an.parameters)
                        if (p.type == AnimatorControllerParameterType.Bool && p.name == name) return an.GetBool(p.nameHash) != value;
                    return true;
                }
                default:
                    return true;   // animator trigger: no readable state, assume it closes
            }
        }
    }
}
