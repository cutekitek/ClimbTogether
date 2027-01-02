using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;

namespace ClimbTogether.Game.Interact
{
    internal sealed class CloseTarget
    {
        public Component Door;
        public string Call;
        public string Arg;
        public bool Delayed;
        public float DelaySeconds;

        public string Describe() => $"{Door.GetType().Name}@{(Door != null ? Door.name : "?")}.{Call}{(Delayed ? $" after {DelaySeconds:0.#}s" : "")}";
    }

    internal static class DoorSwitchTargets
    {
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
                        if (CloserRules.DoorClose.Contains(m)) Add(into, d, m + "()", null, delayed, delay);
                        continue;
                    case CL_HoldLever hinge:
                        if (ShutsHinge(ev, i, hinge, m)) Add(into, hinge, m + "(0)", null, delayed, delay);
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
                        if (CloserRules.IsClosingAnimatorArg(s))
                            Add(into, an, $"{m}({s})", s, delayed, delay);
                        continue;
                    }
                    case UT_ActivatableController ac when CloserRules.ControllerClose.Contains(m):
                        Groups(ac, depth, delayed, delay, into, seen);
                        break;
                }
                if (target is UT_Timer tmr && m == "Play")
                {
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

        private static bool ShutsHinge(UnityEventBase ev, int call, CL_HoldLever hinge, string method)
        {
            if ((method != "SetTargetAngle" && method != "ForceAngle") || !(Mathf.Abs(UnityEventArgs.Float(ev, call)) < 0.5f)) return false;
            for (int i = 0; i < ev.GetPersistentEventCount(); i++)
            {
                if (!ReferenceEquals(ev.GetPersistentTarget(i), hinge)) continue;
                string m = ev.GetPersistentMethodName(i);
                if (m == "SetInteractable" && !UnityEventArgs.Bool(ev, i)) return true;
                if (m == "SetLocked" && UnityEventArgs.Bool(ev, i)) return true;
            }
            return false;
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
            if (door == null || NotADoor(door.name)) return;
            foreach (var t in into)
                if (t.Door == door)
                {
                    if (t.Delayed && !delayed) { t.Delayed = false; t.Call = call; t.Arg = arg; }
                    if (delayed) t.DelaySeconds = Mathf.Max(t.DelaySeconds, delay);
                    return;
                }
            into.Add(new CloseTarget { Door = door, Call = call, Arg = arg, Delayed = delayed, DelaySeconds = delayed ? delay : 0f });
        }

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
                    return true;
            }
        }
    }
}
