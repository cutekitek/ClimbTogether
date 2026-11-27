using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Events;

namespace ClimbTogether.Dev
{
    /// <summary>
    /// Dev-only static analysis of the loaded game data (level prefabs, regions, gamemodes): every UnityEvent persistent
    /// call that touches the death mass (UT_GooController, DEN_DeathFloor, M_Level.SetMassSpeedMult, goo takeovers /
    /// triggers, GameObject.SetActive on mass objects) and, for levels whose name matches a filter, every door / lever /
    /// animator and the full wiring of their events. Written to BepInEx/ct-logs/massscan.txt (dev action <c>massscan</c>).
    /// </summary>
    internal static class MassScan
    {
        private static FieldInfo _fGroup, _fCalls, _fTarget, _fMethod, _fArgs, _fMode;
        private static FieldInfo _aObj, _aInt, _aFloat, _aString, _aBool;

        public static string Run(string filter)
        {
            var sb = new StringBuilder();
            int massCalls = 0;
            try
            {
                foreach (var gm in Resources.FindObjectsOfTypeAll<M_Gamemode>())
                {
                    if (gm == null) continue;
                    sb.Append($"GAMEMODE {gm.name} '{gm.gamemodeName}' endless={gm.isEndless} gooSpeedMult={gm.gooSpeedMult} incMult={gm.gooSpeedIncreaseMult} tags=[{string.Join(",", gm.modeTags ?? new List<string>())}] regions=[");
                    if (gm.regions != null) foreach (var r in gm.regions) sb.Append(r != null ? r.name : "null").Append(',');
                    sb.Append("] objects=[");
                    if (gm.gamemodeObjects != null)
                        foreach (var o in gm.gamemodeObjects)
                        {
                            if (o == null) continue;
                            sb.Append(o.name);
                            if (o.GetComponentInChildren<DEN_DeathFloor>(true) != null) sb.Append("(MASS)");
                            sb.Append(',');
                        }
                    sb.Append("]\n");
                    if (gm.gamemodeObjects != null) foreach (var o in gm.gamemodeObjects) if (o != null) massCalls += ScanObject(sb, "gm:" + gm.name, o, true, false);
                }
                foreach (var r in Resources.FindObjectsOfTypeAll<M_Region>())
                {
                    if (r == null) continue;
                    sb.Append($"REGION {r.name} '{r.regionName}' next={(r.nextRegion != null ? r.nextRegion.name : "-")} height={r.regionHeight} start=[");
                    if (r.startLevels != null) foreach (var l in r.startLevels) sb.Append(l != null ? l.name : "null").Append(',');
                    sb.Append("] subregions=[");
                    if (r.subregionGroups != null)
                        foreach (var g in r.subregionGroups)
                            if (g?.subregions != null)
                                foreach (var s in g.subregions) if (s != null) sb.Append($"{s.name}(mass x{s.massSpeedMult}),");
                    sb.Append("] transitions=[");
                    if (r.transitionLevels != null)
                        foreach (var t in r.transitionLevels)
                        {
                            if (t == null) continue;
                            sb.Append($"{t.name} from {t.fromRegion}: ");
                            if (t.levels != null) foreach (var l in t.levels) sb.Append(l != null ? l.name : "null").Append(' ');
                            if (t.transitionRegion != null) sb.Append("region ").Append(t.transitionRegion.name).Append(' ');
                            if (t.transitionSubRegion != null) sb.Append("subregion ").Append(t.transitionSubRegion.name).Append(' ');
                            sb.Append(';');
                        }
                    sb.Append("]\n");
                }
                foreach (var s in Resources.FindObjectsOfTypeAll<M_Subregion>())
                    if (s != null && !Mathf.Approximately(s.massSpeedMult, 1f)) sb.Append($"SUBREGION {s.name} massSpeedMult={s.massSpeedMult}\n");

                foreach (var f in Resources.FindObjectsOfTypeAll<DEN_DeathFloor>())
                    if (f != null) sb.Append($"DEATHFLOOR {f.name} scene='{f.gameObject.scene.name}' activeSelf={f.gameObject.activeSelf} parent={(f.transform.parent != null ? f.transform.parent.name : "-")} instance={(f == DEN_DeathFloor.instance)}\n");
                var seen = new HashSet<string>();
                foreach (var lvl in Resources.FindObjectsOfTypeAll<M_Level>())
                {
                    if (lvl == null || lvl.gameObject.scene.IsValid()) continue;   // prefabs only
                    if (!seen.Add(lvl.name)) continue;
                    bool detail = !string.IsNullOrEmpty(filter) && (lvl.name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0 ||
                                  (lvl.region != null && lvl.region.name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0) ||
                                  (lvl.subRegion != null && lvl.subRegion.name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0));
                    string head = $"LEVEL {lvl.name} region={(lvl.region != null ? lvl.region.name : "-")} sub={(lvl.subRegion != null ? lvl.subRegion.name : "-")} mass x{lvl.massSpeedMult} safe={lvl.safeArea} last={lvl.lastLevel}";
                    var lsb = new StringBuilder();
                    int n = ScanObject(lsb, lvl.name, lvl.gameObject, true, detail);
                    massCalls += n;
                    if (n > 0 || detail || !Mathf.Approximately(lvl.massSpeedMult, 1f)) sb.Append(head).Append('\n').Append(lsb);
                }
                sb.Append("LEVELNAMES ").Append(string.Join(" ", seen)).Append('\n');
                sb.Insert(0, $"massscan: {seen.Count} level prefabs, {massCalls} mass-related calls, filter '{filter}'\n");
            }
            catch (Exception e) { sb.Append("ERROR " + e); }

            string dir = System.IO.Path.Combine(BepInEx.Paths.BepInExRootPath, "ct-logs");
            System.IO.Directory.CreateDirectory(dir);
            string file = System.IO.Path.Combine(dir, "massscan.txt");
            System.IO.File.WriteAllText(file, sb.ToString());
            return $"{massCalls} mass-related calls -> {file}";
        }

        /// <summary>Scans every component under <paramref name="root"/>; returns the number of mass-related calls.</summary>
        private static int ScanObject(StringBuilder sb, string ctx, GameObject root, bool massOnly, bool detail)
        {
            int n = 0;
            foreach (var mb in root.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (mb == null) continue;
                string path = Path(mb.transform, root.transform) + ":" + mb.GetType().Name;
                if (mb is DEN_DeathFloor) { sb.Append($"  MASS OBJECT {path} active={mb.gameObject.activeSelf}\n"); n++; }
                if (mb is UT_Platform || mb is UT_PathMover || mb is UT_MovingGeometry) sb.Append($"  LIFT component {path} activeSelf={mb.gameObject.activeSelf} y={mb.transform.position.y - root.transform.position.y:0.0}\n");
                if (mb is UT_GooTakeover || mb is UT_GooSpeedZone || mb is UT_GooVisualOverride || mb is UT_GooDoorBreak)
                    sb.Append($"  goo component {path} activeSelf={mb.gameObject.activeSelf}\n");
                bool interesting = detail && (mb is UT_Door || mb is CL_HoldButton || mb is CL_Button || mb is UT_TriggerZone || mb is UT_PlayerTriggerRadius
                                               || mb is UT_ActivatableController || mb is UT_EventController || mb is M_Level || mb is UT_GooTrigger || mb is UT_SimpleAnimatorController
                                               || mb is UT_Timer || mb is UT_Counter || mb is UT_Platform || mb is UT_PathMover || mb.GetType().Name.IndexOf("Hatch", StringComparison.OrdinalIgnoreCase) >= 0
                                               || mb.name.IndexOf("hatch", StringComparison.OrdinalIgnoreCase) >= 0);
                if (interesting)
                {
                    sb.Append($"  * {path} activeSelf={mb.gameObject.activeSelf}");
                    if (mb is UT_Door d) sb.Append($" startOpen={d.startOpen} locked={d.locked} move={d.move} rot={d.rotate} speed={d.moveSpeed}");
                    if (mb is CL_HoldLever) sb.Append(" (lever)");
                    if (mb is UT_GooTrigger gt) sb.Append($" active={gt.active} trigger={gt.trigger} runOnce={gt.runOnce} everyFrame={gt.checkEveryFrame} y={gt.transform.position.y - root.transform.position.y:0.0}");
                    if (mb is UT_TriggerZone tz) sb.Append($" runOnce={tz.runOnce} tags=[{string.Join(",", tz.entityTags ?? new string[0])}] y={tz.transform.position.y - root.transform.position.y:0.0}");
                    if (mb is CL_Button) sb.Append($" y={mb.transform.position.y - root.transform.position.y:0.0}");
                    if (mb is M_Level ml) sb.Append($" entranceY={ml.GetLevelEntrance().position.y - root.transform.position.y:0.0} exitY={ml.GetLevelExit().position.y - root.transform.position.y:0.0}");
                    sb.Append('\n');
                }
                n += ScanFields(sb, path, mb, mb.GetType(), 0, interesting);
            }
            if (detail)
                foreach (var an in root.GetComponentsInChildren<Animator>(true))
                    if (an != null && (an.name.IndexOf("hatch", StringComparison.OrdinalIgnoreCase) >= 0 || an.name.IndexOf("door", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                       an.name.IndexOf("seal", StringComparison.OrdinalIgnoreCase) >= 0 || an.name.IndexOf("elevator", StringComparison.OrdinalIgnoreCase) >= 0))
                    {
                        sb.Append($"  * animator {Path(an.transform, root.transform)} y={an.transform.position.y - root.transform.position.y:0.0} controller={(an.runtimeAnimatorController != null ? an.runtimeAnimatorController.name : "-")} params=[");
                        try { foreach (var p in an.parameters) sb.Append(p.name).Append(':').Append(p.type).Append(','); } catch { }
                        sb.Append("] clips=[");
                        try
                        {
                            if (an.runtimeAnimatorController != null)
                                foreach (var c in an.runtimeAnimatorController.animationClips)
                                {
                                    if (c == null) continue;
                                    sb.Append(c.name).Append('{');
                                    foreach (var e in c.events) sb.Append($"{e.time:0.##}:{e.functionName}({e.stringParameter}),");
                                    sb.Append("},");
                                }
                        }
                        catch { }
                        sb.Append("]\n");
                    }
            return n;
        }

        private static int ScanFields(StringBuilder sb, string path, object obj, Type t, int depth, bool all)
        {
            if (obj == null || depth > 4) return 0;
            int n = 0;
            for (var tt = t; tt != null && tt != typeof(MonoBehaviour) && tt != typeof(object); tt = tt.BaseType)
                foreach (var f in tt.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (!f.IsPublic && f.GetCustomAttribute<SerializeField>() == null) continue;
                    var ft = f.FieldType;
                    object v;
                    try { v = f.GetValue(obj); } catch { continue; }
                    if (v == null) continue;
                    if (v is UnityEventBase ev) n += ScanEvent(sb, path + "." + f.Name, ev, all);
                    else if (typeof(UnityEngine.Object).IsAssignableFrom(ft) || ft.IsPrimitive || ft == typeof(string) || ft.IsEnum) continue;
                    else if (v is IList list)
                    {
                        var et = ft.IsArray ? ft.GetElementType() : (ft.IsGenericType ? ft.GetGenericArguments()[0] : null);
                        if (et == null || typeof(UnityEngine.Object).IsAssignableFrom(et) || et.IsPrimitive || et == typeof(string) || et.IsEnum) continue;
                        for (int i = 0; i < list.Count && i < 64; i++)
                            if (list[i] != null) n += ScanFields(sb, $"{path}.{f.Name}[{i}]", list[i], list[i].GetType(), depth + 1, all);
                    }
                    else if (ft.IsClass && ft.GetCustomAttribute<SerializableAttribute>() != null)
                        n += ScanFields(sb, path + "." + f.Name, v, ft, depth + 1, all);
                }
            return n;
        }

        private static int ScanEvent(StringBuilder sb, string path, UnityEventBase ev, bool all)
        {
            int n = 0;
            IList calls = Calls(ev);
            if (calls == null) return 0;
            for (int i = 0; i < calls.Count; i++)
            {
                var c = calls[i];
                if (c == null) continue;
                var target = _fTarget.GetValue(c) as UnityEngine.Object;
                string method = _fMethod.GetValue(c) as string ?? "";
                string arg = Arg(c);
                bool mass = IsMass(target, method);
                if (mass) n++;
                bool lift = target is UT_Platform || target is UT_PathMover;
                if (lift) n++;
                bool door = IsDoorClose(target, method, arg);
                if (door) n++;
                bool ctrl = !door && (target is UT_EventController || target is UT_Timer || target is UT_ActivatableController || target is UT_Counter);
                if (!mass && !lift && !door && !ctrl && !all) continue;
                string tname = target == null ? "null" : target is Component tc ? $"{tc.GetType().Name}@{tc.name}" : $"{target.GetType().Name}@{target.name}";
                sb.Append($"    {(mass ? "MASS " : lift ? "LIFT " : door ? "DOOR " : ctrl ? "CTRL " : "")}{path} -> {tname}.{method}({arg})\n");
            }
            return n;
        }

        /// <summary>A call that closes a door-like thing (what Doors' zone gating has to catch).</summary>
        private static bool IsDoorClose(UnityEngine.Object target, string method, string arg)
        {
            string s = arg != null ? arg.Trim('"') : "";
            bool word = s.IndexOf("close", StringComparison.OrdinalIgnoreCase) >= 0 || s.IndexOf("shut", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        s.IndexOf("seal", StringComparison.OrdinalIgnoreCase) >= 0;
            switch (target)
            {
                case UT_Door _: return method == "Close" || method == "Deactivate" || method == "Toggle" || method == "ToggleActivated" || method == "SetOpenAmount" || method == "AddOpenAmount";
                case UT_SimpleAnimatorController _: return method == "SetAnimatorBool" && Game.Interact.Hatches.IsClosingArg(s);
                case Animator _: return (method == "SetTrigger" || method == "SetBool") && word;
                case UT_ActivatableController _: return method.StartsWith("Deactivate") || method.StartsWith("Toggle") || method.StartsWith("SoloActivate") || method.StartsWith("SetGroupState");
                default: return false;
            }
        }

        private static bool IsMass(UnityEngine.Object target, string method)
        {
            if (target == null) return false;
            if (target is UT_GooController || target is DEN_DeathFloor || target is UT_GooTakeover || target is UT_GooTrigger || target is UT_GooSpeedZone) return true;
            if (target is M_Level && method == "SetMassSpeedMult") return true;
            if (method.IndexOf("Mass", StringComparison.OrdinalIgnoreCase) >= 0 || method.IndexOf("Goo", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            GameObject go = target as GameObject ?? (target as Component)?.gameObject;
            if (go != null && method == "SetActive" &&
                (go.GetComponentInChildren<DEN_DeathFloor>(true) != null || go.GetComponentInChildren<UT_GooTakeover>(true) != null || go.GetComponentInChildren<UT_GooSpeedZone>(true) != null || go.GetComponentInChildren<UT_GooTrigger>(true) != null))
                return true;
            return false;
        }

        private static IList Calls(UnityEventBase ev)
        {
            try
            {
                if (_fGroup == null) _fGroup = AccessTools.Field(typeof(UnityEventBase), "m_PersistentCalls");
                var group = _fGroup.GetValue(ev);
                if (group == null) return null;
                if (_fCalls == null) _fCalls = AccessTools.Field(group.GetType(), "m_Calls");
                var calls = _fCalls.GetValue(group) as IList;
                if (calls != null && calls.Count > 0 && _fTarget == null)
                {
                    var ct = calls[0].GetType();
                    _fTarget = AccessTools.Field(ct, "m_Target"); _fMethod = AccessTools.Field(ct, "m_MethodName");
                    _fArgs = AccessTools.Field(ct, "m_Arguments"); _fMode = AccessTools.Field(ct, "m_Mode");
                    var at = _fArgs.FieldType;
                    _aObj = AccessTools.Field(at, "m_ObjectArgument"); _aInt = AccessTools.Field(at, "m_IntArgument");
                    _aFloat = AccessTools.Field(at, "m_FloatArgument"); _aString = AccessTools.Field(at, "m_StringArgument");
                    _aBool = AccessTools.Field(at, "m_BoolArgument");
                }
                return calls;
            }
            catch { return null; }
        }

        private static string Arg(object call)
        {
            try
            {
                int mode = Convert.ToInt32(_fMode.GetValue(call));
                var a = _fArgs.GetValue(call);
                switch (mode)
                {
                    case 2: var o = _aObj.GetValue(a) as UnityEngine.Object; return o != null ? o.GetType().Name + "@" + o.name : "null";
                    case 3: return _aInt.GetValue(a).ToString();
                    case 4: return Convert.ToSingle(_aFloat.GetValue(a)).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    case 5: return "\"" + _aString.GetValue(a) + "\"";
                    case 6: return _aBool.GetValue(a).ToString();
                    case 1: return "";
                    default: return "dyn";
                }
            }
            catch { return "?"; }
        }

        /// <summary>
        /// Dev: every player zone / radius in every level prefab whose chain closes a door, gated by Doors or not, and the
        /// ones only the toggle / timer / nested-controller rules catch ("NEW"). Also door closes from per-player sources
        /// the gate cannot see (non-run-once radii, M_Level.enterEvent). Written to ct-logs/doorgates.txt.
        /// </summary>
        public static string DoorGates()
        {
            var sb = new StringBuilder();
            int gated = 0, added = 0, loose = 0;
            var seen = new HashSet<string>();
            foreach (var lvl in Resources.FindObjectsOfTypeAll<M_Level>())
            {
                if (lvl == null || lvl.gameObject.scene.IsValid() || !seen.Add(lvl.name)) continue;
                foreach (var tz in lvl.GetComponentsInChildren<UT_TriggerZone>(true))
                {
                    if (tz == null || tz.entityTags == null || Array.IndexOf(tz.entityTags, "Player") < 0) continue;
                    bool now = Game.Interact.Doors.ClosesDoorPublic(tz.onEnter) || Game.Interact.Doors.ClosesDoorPublic(tz.onExit);
                    if (!now) continue;
                    Game.Interact.Doors.LegacyScan = true;
                    bool old;
                    try { old = Game.Interact.Doors.ClosesDoorPublic(tz.onEnter) || Game.Interact.Doors.ClosesDoorPublic(tz.onExit); }
                    finally { Game.Interact.Doors.LegacyScan = false; }
                    gated++;
                    if (!old) added++;
                    sb.Append($"{(old ? "GATED" : "NEW  ")} {lvl.name} :: zone {Path(tz.transform, lvl.transform)} runOnce={tz.runOnce}\n");
                }
                foreach (var pr in lvl.GetComponentsInChildren<UT_PlayerTriggerRadius>(true))
                {
                    if (pr == null || !Game.Interact.Doors.ClosesDoorPublic(pr.enterEvent)) continue;
                    if (pr.runOnce) { gated++; sb.Append($"GATED {lvl.name} :: radius {Path(pr.transform, lvl.transform)}\n"); }
                    else { loose++; sb.Append($"LOOSE {lvl.name} :: radius {Path(pr.transform, lvl.transform)} (not run-once: per player, not gated)\n"); }
                }
                if (Game.Interact.Doors.ClosesDoorPublic(lvl.enterEvent)) { loose++; sb.Append($"LOOSE {lvl.name} :: M_Level.enterEvent closes a door\n"); }
            }
            sb.Insert(0, $"doorgates: {seen.Count} level prefabs, {gated} gated player zones/radii ({added} only with the toggle/timer rules), {loose} ungated per-player closers\n");
            string dir = System.IO.Path.Combine(BepInEx.Paths.BepInExRootPath, "ct-logs");
            System.IO.Directory.CreateDirectory(dir);
            string file = System.IO.Path.Combine(dir, "doorgates.txt");
            System.IO.File.WriteAllText(file, sb.ToString());
            return $"{gated} gated ({added} new), {loose} loose -> {file}";
        }

        /// <summary>Dev: teleport the local player to the spawn point of the first loaded level whose name contains the fragment.</summary>
        public static string TeleportToLevel(ENT_Player player, string frag, float up)
        {
            var names = new StringBuilder();
            foreach (var kv in LevelSpace.Levels)
            {
                if (kv.Value == null) continue;
                names.Append(kv.Key).Append(':').Append(kv.Value.name).Append(' ');
                if (kv.Value.name.IndexOf(frag, StringComparison.OrdinalIgnoreCase) < 0) continue;
                var ml = kv.Value.GetComponent<M_Level>();
                var pos = (ml != null ? ml.GetSpawnPosition() : kv.Value.position) + Vector3.up * up;
                player.Teleport(pos);
                return $"teleported to level {kv.Key} {kv.Value.name} at {pos}";
            }
            return $"no loaded level matching '{frag}'; loaded: {names}";
        }

        /// <summary>Dev: teleport next to the nearest component (any type) whose GameObject name contains the fragment.</summary>
        public static string TeleportToNamed(ENT_Player player, string frag, float dist)
        {
            Transform best = null; float bd = float.MaxValue;
            foreach (var t in UnityEngine.Object.FindObjectsByType<Transform>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (t == null || t.name.IndexOf(frag, StringComparison.OrdinalIgnoreCase) < 0) continue;
                float d = (t.position - player.transform.position).sqrMagnitude;
                if (d < bd) { bd = d; best = t; }
            }
            if (best == null) return "nothing named " + frag;
            var dest = best.position + best.forward * dist + Vector3.up;
            player.Teleport(dest);
            return $"teleported near '{best.name}' at {best.position} (level {LevelSpace.LevelOf(best)})";
        }

        /// <summary>Dev: press the nearest active CL_Button whose name contains the fragment, as the local player would.</summary>
        public static string Press(ENT_Player player, string frag)
        {
            CL_Button best = null; float bd = float.MaxValue;
            foreach (var b in UnityEngine.Object.FindObjectsByType<CL_Button>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (b == null || b.name.IndexOf(frag, StringComparison.OrdinalIgnoreCase) < 0) continue;
                float d = (b.transform.position - player.transform.position).sqrMagnitude;
                if (d < bd) { bd = d; best = b; }
            }
            if (best == null) return "no button named " + frag;
            best.Interact(Clickable.InteractionInfo.CreateNewInfo(player));
            return $"pressed '{best.name}' at {best.transform.position} ({Mathf.Sqrt(bd):0.0} m)";
        }

        private static string Path(Transform t, Transform root)
        {
            var parts = new List<string>();
            for (var x = t; x != null && x != root; x = x.parent) parts.Add(x.name);
            parts.Reverse();
            return parts.Count == 0 ? "." : string.Join("/", parts);
        }
    }
}
