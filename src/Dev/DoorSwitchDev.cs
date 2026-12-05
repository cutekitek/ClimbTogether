using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using ClimbTogether.Game.Interact;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Events;

namespace ClimbTogether.Dev
{
    /// <summary>
    /// Dev actions for door-closing switches (<see cref="DoorSwitches"/>), reached from DevModule's default branch:
    /// <list type="bullet">
    /// <item><c>doorswitches [levelFilter]</c>: every level / chamber prefab: every switch-like component (buttons,
    /// toggle buttons, hold buttons, levers, item interactors, floppy readers, hand triggers) whose event chain closes a
    /// door, hatch, shutter or gate, with the targets, door sizes and how it is handled in a session →
    /// ct-logs/doorswitches.txt.</item>
    /// <item><c>switches</c>: the door switches of the loaded levels, with the verdict a press by the local player would
    /// get now (host) or the lever permit (client).</item>
    /// <item><c>tpswitch NameFrag [dist]</c>: teleport dist m (default 1.5) in front of the nearest matching door switch.</item>
    /// <item><c>tpdoorway NameFrag [offset] [lateral]</c>: teleport into the doorway of the first door the switch closes;
    /// offset m along the door normal, positive = the switch's side, negative = the far side.</item>
    /// <item><c>pressswitch NameFrag</c>: press the nearest matching door switch as the local player (a click).</item>
    /// <item><c>leverhold NameFrag ANGLE [S]</c>: hold the lever for S s (default 4) and turn it toward ANGLE (as a
    /// client: HoldChange + LeverAngle stream like a real hold).</item>
    /// <item><c>doorstate NameFrag</c>: open / bool state of every door the switch closes; <c>switchstats</c>.</item>
    /// </list>
    /// </summary>
    internal static class DoorSwitchDev
    {
        public static string Run(string[] parts, ENT_Player p)
        {
            if (parts == null || parts.Length == 0) return null;
            string arg = parts.Length > 1 ? parts[1] : "";
            switch (parts[0])
            {
                case "doorswitches": return Scan(arg);
                case "switches": return Live(p);
                case "tpswitch":
                {
                    var s = Nearest(p, arg);
                    if (p == null || s == null) return "no player / no door switch matching '" + arg + "'";
                    float dist = F(parts, 2, 1.5f);
                    var t = s.Source.transform;
                    var dest = t.position + t.forward * dist;
                    p.Teleport(dest);
                    return $"teleported {dist:0.#} m in front of '{s.Name}' ({t.position}) -> {dest}";
                }
                case "tpdoorway":
                {
                    var s = Nearest(p, arg);
                    if (p == null || s == null) return "no player / no door switch matching '" + arg + "'";
                    var target = s.All().FirstOrDefault(x => x.Door != null && DoorwayGeometry.TryGet(x.Door, out _));
                    if (target == null || !DoorwayGeometry.TryGet(target.Door, out var d)) return $"'{s.Name}': no door geometry";
                    float off = F(parts, 2, 0f), lat = F(parts, 3, 0f);
                    // the switch side = where a presser stands (tpswitch: 1.5 m in front of the switch)
                    var st = s.Source.transform;
                    int side = DoorwayRule.SideOf(d, DoorwayGeometry.V(st.position + st.forward * 1.5f));
                    if (side == 0) side = DoorwayRule.SideOf(d, DoorwayGeometry.V(st.position));
                    if (side == 0) side = 1;
                    var n = DoorwayGeometry.U(d.Axis(d.Thin));
                    int up = 0;   // the door axis closest to world up
                    for (int i = 1; i < 3; i++) if (Mathf.Abs(d.Axis(i).Y) > Mathf.Abs(d.Axis(up).Y)) up = i;
                    int w = 3 - d.Thin - up;
                    var c = DoorwayGeometry.U(d.Center);
                    var dest = c + n * (off * side);
                    if (w >= 0 && w < 3 && w != d.Thin && w != up) dest += DoorwayGeometry.U(d.Axis(w)) * lat;
                    if (up != d.Thin) dest.y = c.y - d.HalfOf(up) * Mathf.Abs(d.Axis(up).Y) + 1f;   // on the threshold
                    p.Teleport(dest);
                    return $"teleported to the doorway of '{target.Door.name}' ({d}) offset {off:0.#} m ({(off == 0 ? "in it" : off > 0 ? "switch side" : "far side")}) -> {dest}; in doorway={DoorwayRule.InDoorway(d, DoorwayGeometry.V(dest))}";
                }
                case "pressswitch":
                {
                    var s = Nearest(p, arg);
                    if (p == null || s == null || !(s.Source is CL_Button b)) return "no player / no door switch button matching '" + arg + "'";
                    int before = Clickables.Presses(b);
                    b.Interact(Clickable.InteractionInfo.CreateNewInfo(p));
                    return $"pressed '{s.Name}' {s.Id} (presses here {before} -> {Clickables.Presses(b)}{(b is CL_ToggleButton tb ? ", state " + tb.state : "")}); last: {DoorSwitches.Last}";
                }
                case "ensureopen":   // press the switch once if none of its doors is open (an opening press is never gated)
                {
                    var s = Nearest(p, arg);
                    if (p == null || s == null || !(s.Source is CL_Button b)) return "no player / no door switch button matching '" + arg + "'";
                    var v = DoorSwitches.DevVerdict(s, Net.LocalPeer);
                    if (v.Closing > 0) return $"'{s.Name}': {v.Closing} door(s) open already: {DoorState(s)}";
                    b.Interact(Clickable.InteractionInfo.CreateNewInfo(p));
                    return $"'{s.Name}': doors were closed, pressed to open: {DoorSwitches.Last}";
                }
                case "leverhold":
                {
                    var s = Nearest(p, arg, levers: true);
                    if (p == null || s == null || !(s.Source is CL_HoldLever lv)) return "no player / no door lever matching '" + arg + "'";
                    float angle = F(parts, 2, 0f), secs = F(parts, 3, 4f);
                    // "snapN": the angle of snap point N
                    if (parts.Length > 2 && parts[2].StartsWith("snap") && int.TryParse(parts[2].Substring(4), out int si) && lv.snapPoints != null && si >= 0 && si < lv.snapPoints.Length)
                        angle = lv.snapPoints[si].angle;
                    p.StartCoroutine(Hold(lv, s.Id, angle, secs));
                    return $"holding lever '{s.Name}' {s.Id} toward {angle:0} deg for {secs:0.#} s (now {CurAngle(lv):0.0})";
                }
                case "doorstate":
                {
                    var s = Nearest(p, arg);
                    if (s == null) return "no door switch matching '" + arg + "'";
                    return $"'{s.Name}' {s.Id}: " + DoorState(s);
                }
                case "switchstats": return DoorSwitches.Describe() + " | " + Doors.Describe() + " | last: " + DoorSwitches.Last;
                default: return null;
            }
        }

        private static float F(string[] parts, int i, float def) =>
            parts.Length > i && float.TryParse(parts[i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float v) ? v : def;

        private static readonly AccessTools.FieldRef<CL_HoldLever, float> CurAngle = AccessTools.FieldRefAccess<CL_HoldLever, float>("currentAngle");

        private static IEnumerator Hold(CL_HoldLever lv, NetId id, float angle, float secs)
        {
            if (Net.IsClient) Net.Send(new HoldChange { Id = id, Start = true, Value = lv.curValue }, Target.Host);
            float end = Time.time + secs;
            CtLog.Info($"[Dev] leverhold '{lv.name}': start at {CurAngle(lv):0.0}");
            while (Time.time < end && lv != null)
            {
                lv.ForceAngle(Mathf.MoveTowards(CurAngle(lv), angle, 40f));   // like a remote holder's stream (Clickables.OnLever); the snap clamp still applies
                if (Net.IsClient) Net.Send(new LeverAngle { Id = id, Angle = CurAngle(lv) }, Target.Host, Delivery.Unreliable);
                yield return new WaitForSeconds(0.1f);
            }
            if (lv == null) yield break;
            if (Net.IsClient)
            {
                Net.Send(new LeverAngle { Id = id, Angle = CurAngle(lv) }, Target.Host);
                Net.Send(new HoldChange { Id = id, Start = false, Value = lv.curValue }, Target.Host);
            }
            var snaps = lv.snapPoints == null ? "" : string.Join(",", lv.snapPoints.Select(sp => $"{sp.angle:0}{(sp.isActive ? "*" : "")}"));
            CtLog.Info($"[Dev] leverhold '{lv.name}': released at {CurAngle(lv):0.0} (snaps {snaps})");
        }

        private static string DoorState(DoorSwitches.Switch s)
        {
            var sb = new StringBuilder();
            foreach (var t in s.All())
            {
                if (t.Door == null) continue;
                sb.Append(t.Door.name).Append('=');
                switch (t.Door)
                {
                    case UT_Door d: sb.Append(d.IsOpen() ? "open" : "closed").Append($"@{d.transform.position}"); break;
                    case UT_SimpleAnimatorController sac:
                    {
                        var an = sac.GetComponent<Animator>();
                        if (an != null && an.isActiveAndEnabled)
                            foreach (var pr in an.parameters) if (pr.type == AnimatorControllerParameterType.Bool) sb.Append($"{pr.name}:{an.GetBool(pr.nameHash)} ");
                        break;
                    }
                    default: sb.Append("(animator trigger)"); break;
                }
                sb.Append("; ");
            }
            if (s.Source is CL_ToggleButton tb) sb.Append($"toggle state={tb.state}; ");
            if (s.Source is CL_Button b) sb.Append($"presses={Clickables.Presses(b)}");
            if (s.Source is CL_HoldLever lv) sb.Append($"angle={CurAngle(lv):0.0} permit={s.Permit} snaps=" + (lv.snapPoints == null ? "-" : string.Join(",", lv.snapPoints.Select(sp => $"{sp.angle:0}+-{sp.snapRange:0}{(sp.isActive ? "*" : "")}"))) + $" range={lv.minAngle:0}..{lv.maxAngle:0}");
            return sb.ToString();
        }

        private static DoorSwitches.Switch Nearest(ENT_Player p, string frag, bool levers = false)
        {
            DoorSwitches.Switch best = null; float bd = float.MaxValue;
            Vector3 from = p != null ? p.transform.position : Vector3.zero;
            bool exact = frag.StartsWith("=");
            string f = exact ? frag.Substring(1) : frag;
            foreach (var s in DoorSwitches.AllSwitches)
            {
                if (s.Source == null || !s.Source.gameObject.activeInHierarchy || (levers && !s.IsLever)) continue;
                if (exact ? !string.Equals(s.Name, f, StringComparison.OrdinalIgnoreCase)
                          : f.Length > 0 && s.Path.IndexOf(f, StringComparison.OrdinalIgnoreCase) < 0) continue;
                float dd = (s.Source.transform.position - from).sqrMagnitude;
                if (dd < bd) { bd = dd; best = s; }
            }
            return best;
        }

        private static string Live(ENT_Player p)
        {
            var sb = new StringBuilder();
            sb.Append($"{DoorSwitches.Count} door switches; ");
            foreach (var s in DoorSwitches.AllSwitches)
            {
                if (s.Source == null) continue;
                sb.Append($"\n  '{s.Path}' {s.Id} [{DoorSwitches.Kind(s)}] {DoorSwitches.Targets(s)} :: {DoorState(s)}");
                if (Net.IsHost)
                {
                    var v = DoorSwitches.DevVerdict(s, Net.LocalPeer);
                    sb.Append($" :: verdict for the host: {(v.Text ?? (v.Closing == 0 ? "closes nothing now" : "may close"))} [{v.Detail}]");
                }
                else if (s.IsLever) sb.Append($" :: permit {s.Permit} {s.Text}");
            }
            return sb.ToString();
        }

        // ------------------------------------------------------------------ prefab scan

        private static readonly string[] SwitchTypes =
            { "CL_Button", "CL_ToggleButton", "CL_HoldButton", "CL_HoldLever", "UT_ItemInteractor", "UT_InsertableItem", "UT_InsertableFloppy", "OS_FloppyReader", "UT_HandTrigger", "UT_ItemRecharger" };

        private static string Scan(string filter)
        {
            var levels = DoorCloserScan.CollectLevels(out string dbInfo);
            var rows = new List<string>();
            var counts = new Dictionary<string, int>();
            int sources = 0, gated = 0;
            var stopsMass = AccessTools.Method(typeof(Hatches), "StopsMass");
            var liftScan = AccessTools.Method(typeof(Lifts), "Scan");
            foreach (var kv in levels.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                if (filter.Length > 0 && kv.Key.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                var root = kv.Value;
                foreach (var c in root.GetComponentsInChildren<MonoBehaviour>(true))
                {
                    if (c == null || Array.IndexOf(SwitchTypes, c.GetType().Name) < 0) continue;
                    foreach (var (field, ev) in EventsOf(c))
                    {
                        var targets = DoorSwitchTargets.Collect(ev);
                        if (targets.Count == 0) continue;
                        sources++;
                        var sized = new List<string>(); var small = new List<string>();
                        foreach (var t in targets)
                        {
                            bool ok = DoorwayGeometry.DoorSized(t.Door, out var size);
                            (ok ? sized : small).Add($"{t.Describe()} [{size.x:0.0}x{size.y:0.0}x{size.z:0.0} m]");
                        }
                        string how = Handling(c, field, sized.Count > 0, stopsMass, liftScan);
                        if (how.StartsWith("GATED")) gated++;
                        string key = how.Split(':')[0];
                        counts[key] = counts.TryGetValue(key, out var n) ? n + 1 : 1;
                        rows.Add($"{kv.Key} | {PathOf(c.transform, root.transform)} | {c.GetType().Name}.{field} | {how} | doors: {(sized.Count > 0 ? string.Join("; ", sized) : "-")} | not door-sized: {(small.Count > 0 ? string.Join("; ", small) : "-")}");
                    }
                }
            }
            var sb = new StringBuilder();
            sb.Append($"doorswitches: {levels.Count} prefabs ({dbInfo}){(filter.Length > 0 ? " filter " + filter : "")}; {sources} switch events that close something; {gated} gated by DoorSwitches\n");
            foreach (var kv in counts.OrderByDescending(k => k.Value)) sb.Append($"  {kv.Key}: {kv.Value}\n");
            sb.Append("rows: level | object path | component.event | handling | door-sized targets [size] | other targets\n");
            foreach (var r in rows) sb.Append(r).Append('\n');
            string dir = System.IO.Path.Combine(BepInEx.Paths.BepInExRootPath, "ct-logs");
            System.IO.Directory.CreateDirectory(dir);
            string file = System.IO.Path.Combine(dir, "doorswitches.txt");
            System.IO.File.WriteAllText(file, sb.ToString());
            return $"{levels.Count} prefabs, {sources} closing switch events, {gated} gated -> {file}";
        }

        private static string Handling(MonoBehaviour c, string field, bool doorSized, MethodInfo stopsMass, MethodInfo liftScan)
        {
            if (Computers.IsLocalOnly(c)) return "per-player computer: local only";
            if (c.GetComponentInParent<GameEntity>() != null) return "entity part: entity sync";
            if (c is CL_Button b)
            {
                try
                {
                    var a = new object[] { b, null };
                    if (stopsMass != null && (bool)stopsMass.Invoke(null, a)) return "seal button: Hatches gate (every living player above the hatch)";
                    var la = new object[] { b, null, null };
                    liftScan?.Invoke(null, la);
                    if (la[1] != null) return "lift button: Lifts gate (every living player in the cabin)";
                }
                catch (Exception e) { CtLog.Debug("[Dev] doorswitches: " + e.Message); }
                if (!doorSized) return "not gated: closes nothing door-sized (switch handle / flap)";
                if (field == "activeEvent" || field == "onEvent" || field == "offEvent") return "GATED: press (click / hit) run by the host, doorway rule";
            }
            if (c is CL_HoldLever)
            {
                if (!doorSized) return "not gated: closes nothing door-sized";
                if (field.StartsWith("snapPoints")) return field.EndsWith("onEntered") ? "GATED: lever snap held back until the doorway is clear" : "not gated: snap exit";
                if (field == "angleOutput") return "GATED: lever angle output held from turning shut";
            }
            if (!doorSized) return "not gated: closes nothing door-sized";
            return "NOT GATED: " + c.GetType().Name + "." + field;
        }

        private static IEnumerable<(string, UnityEventBase)> EventsOf(MonoBehaviour c)
        {
            for (var t = c.GetType(); t != null && t != typeof(MonoBehaviour); t = t.BaseType)
                foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    object v;
                    try { v = f.GetValue(c); } catch { continue; }
                    if (v is UnityEventBase ue) { yield return (f.Name, ue); continue; }
                    if (!(v is IList list) || v is string) continue;
                    for (int i = 0; i < list.Count; i++)
                    {
                        var el = list[i];
                        if (el == null || el is UnityEngine.Object) continue;
                        foreach (var sf in el.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                            if (typeof(UnityEventBase).IsAssignableFrom(sf.FieldType) && sf.GetValue(el) is UnityEventBase se)
                                yield return ($"{f.Name}[{i}].{sf.Name}", se);
                    }
                }
        }

        private static string PathOf(Transform t, Transform root)
        {
            var parts = new List<string>();
            for (var x = t; x != null && x != root; x = x.parent) parts.Add(x.name);
            parts.Reverse();
            return string.Join("/", parts);
        }
    }
}
