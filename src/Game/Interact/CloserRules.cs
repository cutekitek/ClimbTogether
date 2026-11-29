using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Events;

namespace ClimbTogether.Game.Interact
{
    /// <summary>
    /// "Does this UnityEvent close something behind the players?" Shared by the Doors gate and the dev scanner
    /// (<c>doorclosers</c>, docs/analysis/08-door-closers.md) so both always agree.
    /// <para>A chain closes something when it reaches, directly or through relays:</para>
    /// <list type="bullet">
    /// <item>UT_Door Close / Deactivate / Toggle / ToggleActivated / SetOpenAmount / AddOpenAmount, SetLocked(true);</item>
    /// <item>an animator hatch (UT_SimpleAnimatorController.SetAnimatorBool("Open:false" / "close:true")) or an Animator
    /// trigger / bool whose name says close / shut;</item>
    /// <item>a UT_ActivatableController group switch on a group holding a door (or a toggle / controller closing one);</item>
    /// </list>
    /// Level unloads (UT_WorldLoaderController.UnloadPreviousLevels / DeleteOtherBranches) are not closers: gating them
    /// would hold shortcut generators that share their zone until teammates who took the main path arrive. Streaming
    /// protects the levels players stand in, and a gated chain lets them unload like vanilla (World/ScriptedUnload.cs).
    /// Relays followed: UT_EventController, UT_ActivatableController events, UT_Toggle, UT_Timer, UT_RandomTimer,
    /// UT_Counter, UT_Gate_And, UT_EventChance, UT_SpawnChance, UT_PlayEvents, UT_CheckFlag, UT_StatChecker,
    /// UT_ItemDetector, UT_InventoryChecker, ENV_WarpFissure.OnBlinkTeleport.
    /// </summary>
    internal static class CloserRules
    {
        /// <summary>Rule sets: before 0.3.4 (no toggles / timers), 0.3.4 (this file's predecessor in Doors), current.</summary>
        internal enum Rules { Legacy, V034, Current }

        private static readonly HashSet<string> DoorClose = new HashSet<string> { "Close", "Deactivate", "Toggle", "ToggleActivated", "SetOpenAmount", "AddOpenAmount" };
        private static readonly HashSet<string> ControllerClose = new HashSet<string>
            { "Deactivate", "DeactivateGroups", "DeactivateAllGroups", "SoloActivateGroups", "ToggleGroup", "ToggleAllGroups", "ToggleActivated", "SetGroupState", "SetGroupStates" };

        /// <summary>Relay method → the UnityEvent fields (on the target) that the call can fire. Field "a.b" = list a, element field b.</summary>
        private static readonly Dictionary<string, Dictionary<string, string[]>> Relays = new Dictionary<string, Dictionary<string, string[]>>
        {
            ["UT_RandomTimer"] = new Dictionary<string, string[]> { ["Play"] = new[] { "runEvent" } },
            ["UT_Counter"] = new Dictionary<string, string[]> { ["AddCount"] = new[] { "addCountEvent", "counterEvents.countEvent" } },
            ["UT_DrainingCounter"] = new Dictionary<string, string[]> { ["AddCount"] = new[] { "addCountEvent", "counterEvents.countEvent" } },
            ["UT_Gate_And"] = new Dictionary<string, string[]> { ["SetA"] = new[] { "trueEvent", "falseEvent" }, ["SetB"] = new[] { "trueEvent", "falseEvent" }, ["Check"] = new[] { "trueEvent", "falseEvent" } },
            ["UT_EventChance"] = new Dictionary<string, string[]> { ["Check"] = new[] { "successEvent", "failEvent" } },
            ["UT_SpawnChance"] = new Dictionary<string, string[]> { ["Check"] = new[] { "onSuccess", "onFail" } },
            ["UT_PlayEvents"] = new Dictionary<string, string[]> { ["PlayEvent"] = new[] { "playEvent" } },
            ["UT_CheckFlag"] = new Dictionary<string, string[]> { ["CheckFlag"] = new[] { "flagTrueEvent", "flagFalseEvent" } },
            ["UT_StatChecker"] = new Dictionary<string, string[]> { ["Check"] = new[] { "trueEvent", "falseEvent" } },
            ["UT_ItemDetector"] = new Dictionary<string, string[]> { ["Search"] = new[] { "searchSuccess", "searchFail" } },
            ["UT_InventoryChecker"] = new Dictionary<string, string[]> { ["Check"] = new[] { "hasItemEvent", "noItemEvent" } },
            ["ENV_WarpFissure"] = new Dictionary<string, string[]> { ["OnBlinkTeleport"] = new[] { "onBlinkTeleport" } },
        };

        public static bool Closes(UnityEventBase ev, Rules r)
        {
            try { return Walk(ev, r, 0, null); }
            catch (Exception e) { CtLog.Debug("[Doors] event scan: " + e.Message); return false; }
        }

        /// <summary>Every closing call reachable from the event, as "Type@object.Method(arg)" (dev scanner).</summary>
        public static List<string> Trace(UnityEventBase ev, Rules r)
        {
            var hits = new List<string>();
            try { Walk(ev, r, 0, hits); }
            catch (Exception e) { hits.Add("scan error: " + e.Message); }
            return hits;
        }

        private static bool Walk(UnityEventBase ev, Rules r, int depth, List<string> hits)
        {
            if (ev == null || depth > 6) return false;
            bool any = false;
            int n = ev.GetPersistentEventCount();
            for (int i = 0; i < n; i++)
            {
                var target = ev.GetPersistentTarget(i);
                string m = ev.GetPersistentMethodName(i) ?? "";
                if (target == null) continue;
                string what = DirectCloser(ev, i, target, m, r, depth);
                if (what != null)
                {
                    any = true;
                    if (hits == null) return true;
                    if (!hits.Contains(what)) hits.Add(what);
                    continue;
                }
                foreach (var sub in Relayed(ev, i, target, m, r))
                    if (Walk(sub, r, depth + 1, hits)) { any = true; if (hits == null) return true; }
            }
            return any;
        }

        private static string Describe(UnityEngine.Object target, string m, string arg)
            => $"{target.GetType().Name}@{target.name}.{m}({arg})";

        /// <summary>The call itself closes / locks something: its description, else null.</summary>
        private static string DirectCloser(UnityEventBase ev, int i, UnityEngine.Object target, string m, Rules r, int depth)
        {
            switch (target)
            {
                case UT_Door _:
                    if (DoorClose.Contains(m)) return Describe(target, m, "");
                    if (r == Rules.Current && m == "SetLocked" && UnityEventArgs.Bool(ev, i)) return Describe(target, m, "true");
                    return null;
                case UT_ActivatableController ac:
                    return ControllerClose.Contains(m) && ControllerHasDoor(ac, r, depth) ? Describe(target, m, "door group") : null;
                case UT_SimpleAnimatorController _:
                {
                    string s = UnityEventArgs.String(ev, i);
                    return m == "SetAnimatorBool" && Hatches.IsClosingArg(s) ? Describe(target, m, s) : null;
                }
                case Animator _:
                {
                    string s = UnityEventArgs.String(ev, i);
                    return s != null && (s.IndexOf("close", StringComparison.OrdinalIgnoreCase) >= 0 || s.IndexOf("shut", StringComparison.OrdinalIgnoreCase) >= 0)
                        ? Describe(target, m, s) : null;
                }
            }
            return null;
        }

        /// <summary>The UnityEvents a relay call can fire.</summary>
        internal static IEnumerable<UnityEventBase> Relayed(UnityEventBase ev, int i, UnityEngine.Object target, string m, Rules r)
        {
            switch (target)
            {
                case UT_EventController ec when ec.events != null:
                {
                    if (m != "PlayEvent" && m != "PlayAllEvents") yield break;
                    string name = m == "PlayEvent" ? UnityEventArgs.String(ev, i) : null;
                    foreach (var c in ec.events)
                    {
                        if (c == null) continue;
                        if (name != null && c.name != name && !IsFalseEventOf(ec, name, c.name)) continue;
                        yield return c.playEvents;
                    }
                    yield break;
                }
                case UT_ActivatableController ac:
                    yield return ac.activateEvent;
                    yield return ac.deactivateEvent;
                    yield break;
                case UT_Toggle tg when r != Rules.Legacy:
                {
                    bool on = m == "Activate" || (m == "SetState" && UnityEventArgs.Bool(ev, i)), off = m == "Deactivate" || (m == "SetState" && !UnityEventArgs.Bool(ev, i));
                    bool flip = m == "Toggle" || m == "ToggleActivated";
                    if (on || flip) yield return tg.activateEvent;
                    if (off || flip) yield return tg.deactivateEvent;
                    yield break;
                }
                case UT_Timer tm when r != Rules.Legacy:
                    if (m != "Play") yield break;
                    yield return tm.endEvent;
                    if (tm.otherEvents != null) foreach (var oe in tm.otherEvents) if (oe != null) yield return oe.timeEvent;
                    yield break;
            }
            if (r != Rules.Current) yield break;
            if (!Relays.TryGetValue(target.GetType().Name, out var methods) || !methods.TryGetValue(m, out var fields)) yield break;
            foreach (var f in fields)
                foreach (var e in EventsAt(target, f))
                    yield return e;
        }

        /// <summary>UnityEvent field "name", or "list.field" for every element of a list field.</summary>
        internal static IEnumerable<UnityEventBase> EventsAt(object target, string path)
        {
            int dot = path.IndexOf('.');
            var f = AccessTools.Field(target.GetType(), dot < 0 ? path : path.Substring(0, dot));
            object v = null;
            try { v = f?.GetValue(target); } catch { }
            if (v == null) yield break;
            if (dot < 0) { if (v is UnityEventBase ue) yield return ue; yield break; }
            if (!(v is IEnumerable list)) yield break;
            string sub = path.Substring(dot + 1);
            foreach (var el in list)
            {
                if (el == null) continue;
                var sf = AccessTools.Field(el.GetType(), sub);
                if (sf?.GetValue(el) is UnityEventBase se) yield return se;
            }
        }

        private static bool IsFalseEventOf(UT_EventController ec, string played, string candidate)
        {
            foreach (var c in ec.events)
                if (c != null && c.name == played && !string.IsNullOrEmpty(c.falseEventName) && c.falseEventName == candidate) return true;
            return false;
        }

        /// <summary>Does a group of this controller hold a door, or a toggle / nested controller that closes one?</summary>
        private static bool ControllerHasDoor(UT_ActivatableController ac, Rules r, int depth)
        {
            if (ac.activatableGroups == null || depth > 6) return false;
            foreach (var g in ac.activatableGroups)
            {
                if (g?.activatables == null) continue;
                foreach (var go in g.activatables)
                {
                    if (go == null) continue;
                    if (go.GetComponent<UT_Door>() != null) return true;
                    if (r == Rules.Legacy) continue;
                    var tg = go.GetComponent<UT_Toggle>();
                    if (tg != null && (Walk(tg.activateEvent, r, depth + 1, null) || Walk(tg.deactivateEvent, r, depth + 1, null))) return true;
                    var sub = go.GetComponent<UT_ActivatableController>();
                    if (sub != null && sub != ac && ControllerHasDoor(sub, r, depth + 1)) return true;
                }
            }
            return false;
        }
    }
}
