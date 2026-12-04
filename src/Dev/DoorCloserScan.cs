using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using ClimbTogether.Game.Interact;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Events;

namespace ClimbTogether.Dev
{
    /// <summary>
    /// Dev action <c>doorclosers</c>: walks every level prefab of the game's level database (CL_AssetManager databases:
    /// campaign, Endless, training, challenge and dev levels alike, plus loaded chamber prefabs) and lists every event
    /// source whose chain closes or locks a door / hatch / shutter / gate or unloads the levels behind the players
    /// (<see cref="CloserRules"/>). For each: level, object path, trigger type, the closing calls, whether 0.3.4 gated it
    /// and whether it is gated now (<see cref="Doors.GateKindOf"/>). Written to BepInEx/ct-logs/doorclosers.txt
    /// (summary first, then one line per mechanism); docs/analysis/08-door-closers.md is generated from it.
    /// </summary>
    internal static class DoorCloserScan
    {
        private sealed class Row
        {
            public string Level, Path, Source, Kind, Closers;
            public bool Before, Now;
            public string Gate;
        }

        /// <summary>Components that only relay events (they are followed by the rules, not listed as sources) unless
        /// they start on their own (flag field true).</summary>
        private static readonly Dictionary<string, string[]> RelayAutoFlags = new Dictionary<string, string[]>
        {
            ["UT_EventController"] = new string[0],
            ["UT_ActivatableController"] = new string[0],
            ["UT_Toggle"] = new[] { "runOnStart", "triggerCurrentStateEventsOnEnable" },
            ["UT_Timer"] = new[] { "runOnAwake" },
            ["UT_RandomTimer"] = new[] { "runOnAwake" },
            ["UT_Counter"] = new string[0],
            ["UT_DrainingCounter"] = new string[0],
            ["UT_Gate_And"] = new string[0],
            ["UT_EventChance"] = new[] { "onStart", "onEnable" },
            ["UT_SpawnChance"] = new[] { "checkOnStart" },
            ["UT_PlayEvents"] = new[] { "playOnStart", "playOnEnable" },
            ["UT_CheckFlag"] = new[] { "checkOnEnable", "checkOnStart", "checkOnTick" },
            ["UT_StatChecker"] = new string[0],
            ["UT_ItemDetector"] = new[] { "runContinuouslyUntilFound" },
            ["UT_InventoryChecker"] = new[] { "checkEveryFrame", "checkOnStart" },
            ["UT_Door"] = new string[0],
            ["ENV_WarpFissure"] = new string[0],
        };

        public static string Run()
        {
            var levels = CollectLevels(out string dbInfo);
            var rows = new List<Row>();
            foreach (var kv in levels.OrderBy(k => k.Key, StringComparer.Ordinal))
                ScanRoot(kv.Key, kv.Value, rows);

            var sb = new StringBuilder();
            int before = rows.Count(r => r.Before), now = rows.Count(r => r.Now);
            sb.Append($"doorclosers: {levels.Count} level/chamber prefabs ({dbInfo}); {rows.Count} closing mechanisms; gated in 0.3.4: {before}; gated now: {now}\n");
            sb.Append("by trigger type (kind / source type.event : count, gated now):\n");
            foreach (var g in rows.GroupBy(r => r.Kind + " / " + r.Source).OrderByDescending(g => g.Count()))
                sb.Append($"  {g.Key}: {g.Count()} ({g.Count(r => r.Now)} gated, {g.Count(r => r.Before)} before)\n");
            sb.Append("by closing call:\n");
            var callCounts = new Dictionary<string, int>();
            foreach (var r in rows)
                foreach (var c in r.Closers.Split(new[] { "; " }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string k = c.Substring(0, c.IndexOf('@') < 0 ? c.Length : c.IndexOf('@')) + "." + MethodOf(c);
                    callCounts[k] = callCounts.TryGetValue(k, out var n) ? n + 1 : 1;
                }
            foreach (var kv in callCounts.OrderByDescending(k => k.Value)) sb.Append($"  {kv.Key}: {kv.Value}\n");
            sb.Append("rows: level | object path | kind | source | gated 0.3.4 | gated now (how) | closing calls\n");
            foreach (var r in rows)
                sb.Append($"{r.Level} | {r.Path} | {r.Kind} | {r.Source} | {(r.Before ? "yes" : "no")} | {(r.Now ? "yes" : "no")} ({r.Gate}) | {r.Closers}\n");

            string dir = System.IO.Path.Combine(BepInEx.Paths.BepInExRootPath, "ct-logs");
            System.IO.Directory.CreateDirectory(dir);
            string file = System.IO.Path.Combine(dir, "doorclosers.txt");
            System.IO.File.WriteAllText(file, sb.ToString());
            return $"{levels.Count} prefabs, {rows.Count} closers, gated before {before}, now {now} -> {file}";
        }

        private static string MethodOf(string call)
        {
            int par = call.LastIndexOf('(');
            int dot = par < 0 ? -1 : call.LastIndexOf('.', par);
            return dot >= 0 && par > dot ? call.Substring(dot + 1, par - dot - 1) : "?";
        }

        // ------------------------------------------------------------------ level database

        /// <summary>Level prefabs from every CL_AssetManager database (all list fields holding levels / level asset
        /// holders), plus any other loaded M_Level / M_Chamber prefab.</summary>
        internal static Dictionary<string, GameObject> CollectLevels(out string info)
        {
            var result = new Dictionary<string, GameObject>();
            int fromDb = 0, holders = 0;
            var fieldsUsed = new HashSet<string>();
            try
            {
                if (AccessTools.Field(typeof(CL_AssetManager), "databases")?.GetValue(null) is IEnumerable dbs)
                    foreach (var holder in dbs)
                    {
                        var db = holder == null ? null : AccessTools.Field(holder.GetType(), "database")?.GetValue(holder);
                        if (db == null) continue;
                        foreach (var f in AccessTools.GetDeclaredFields(db.GetType()))
                        {
                            if (!(f.GetValue(db) is IEnumerable list) || f.FieldType == typeof(string)) continue;
                            foreach (var el in list)
                            {
                                GameObject go = null;
                                if (el is M_Level ml) go = ml.gameObject;
                                else if (el is M_Level.LevelAssetHolder h) { holders++; try { go = h.GetLevel()?.gameObject; } catch { } }
                                else if (el is GameObject g && g.GetComponent<M_Level>() != null) go = g;
                                if (go == null) continue;
                                fieldsUsed.Add(f.Name);
                                if (!result.ContainsKey(go.name)) { result[go.name] = go; fromDb++; }
                            }
                        }
                    }
            }
            catch (Exception e) { CtLog.Warn("[Dev] doorclosers: level database: " + e.Message); }
            int extra = 0;
            foreach (var lvl in Resources.FindObjectsOfTypeAll<M_Level>())
                if (lvl != null && !lvl.gameObject.scene.IsValid() && !result.ContainsKey(lvl.name)) { result[lvl.name] = lvl.gameObject; extra++; }
            int chambers = 0;
            foreach (var ch in Resources.FindObjectsOfTypeAll<M_Chamber>())
                if (ch != null && !ch.gameObject.scene.IsValid() && !result.ContainsKey(ch.name)) { result[ch.name] = ch.gameObject; chambers++; }
            info = $"{fromDb} from the level database [{string.Join(",", fieldsUsed)}; {holders} asset holders], {extra} other loaded level prefabs, {chambers} chamber prefabs";
            return result;
        }

        // ------------------------------------------------------------------ sources

        private static void ScanRoot(string levelName, GameObject root, List<Row> rows)
        {
            foreach (var c in root.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (c == null) continue;
                string type = c.GetType().Name;
                if (RelayAutoFlags.TryGetValue(type, out var autoFlags) && !AnyFlag(c, autoFlags)) continue;
                foreach (var (field, ev) in EventsOf(c))
                {
                    var hits = CloserRules.Trace(ev, CloserRules.Rules.Current);
                    if (hits.Count == 0) continue;
                    var gate = Doors.GateKindOf(c, field);
                    rows.Add(new Row
                    {
                        Level = levelName,
                        Path = Path(c.transform, root.transform),
                        Source = type + "." + field,
                        Kind = KindOf(c, field, autoFlags != null),
                        Before = GatedIn034(c, field, ev),
                        Now = gate != null,
                        Gate = gate ?? NotGatedReason(c, KindOf(c, field, autoFlags != null)),
                        Closers = string.Join("; ", hits),
                    });
                }
            }
        }

        private static bool AnyFlag(object c, string[] flags)
        {
            foreach (var f in flags)
                if (AccessTools.Field(c.GetType(), f)?.GetValue(c) is bool b && b) return true;
            return false;
        }

        /// <summary>Every UnityEvent field of a component, including those inside serializable list elements.</summary>
        private static IEnumerable<(string, UnityEventBase)> EventsOf(MonoBehaviour c)
        {
            for (var t = c.GetType(); t != null && t != typeof(MonoBehaviour); t = t.BaseType)
                foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    object v;
                    try { v = f.GetValue(c); } catch { continue; }
                    if (v is UnityEventBase ue) { yield return (f.Name, ue); continue; }
                    if (!(v is IList list) || v is string || f.FieldType.IsArray && f.FieldType.GetElementType().IsPrimitive) continue;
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

        private static string KindOf(MonoBehaviour c, string field, bool relayAuto)
        {
            switch (c)
            {
                case UT_TriggerZone tz:
                    return tz.entityTags != null && Array.IndexOf(tz.entityTags, "Player") >= 0
                        ? $"player zone ({(field == "onExit" ? "exit" : "enter")}{(tz.runOnce ? ", run once" : "")})" : "entity zone";
                case UT_PlayerTriggerRadius pr: return $"player radius ({(field == "exitEvent" ? "exit" : "enter")}{(pr.runOnce ? ", run once" : "")})";
                case M_Level _: return field.StartsWith("loadStates") ? "level load state" : "level enter (local player)";
                case Clickable _:
                    return "player action (button/lever)";
            }
            if (relayAuto && c is UT_Toggle && field == "deactivateEvent")
                return "toggle state on enable (initial or replayed state)";
            if (relayAuto) return "auto start (on start / enable / timer)";
            string t = c.GetType().Name;
            if (t.Contains("Look")) return "player look";
            if (t.Contains("Hand")) return "player hands";
            if (t.Contains("Height")) return "height check";
            if (t.Contains("Chamber")) return "chamber enter/leave";
            if (t.StartsWith("DEN_") || t.StartsWith("AI") || t.Contains("Denizen") || t.Contains("Lockout")) return "entity / AI";
            return "other";
        }

        private static string NotGatedReason(MonoBehaviour c, string kind)
        {
            switch (kind)
            {
                case "player action (button/lever)": return "deliberate press: run by the host for everyone";
                case "entity zone": return "not a player trigger: host-run";
                case "entity / AI": return "entity event: host-run";
                case "toggle state on enable (initial or replayed state)": return "re-applies the toggle state when its level is enabled; the state only changes through gated zones or host-run chains";
                case "auto start (on start / enable / timer)": return "timer / cycle: the host's cycle is authoritative (Doors.Cycling)";
            }
            string t = c.GetType().Name;
            if (t == "UT_Damage") return "damage to the object: host-run (deliberate hit)";
            if (t == "UT_GooTrigger") return "death mass reaches it: host-run";
            if (t == "UT_PathMover") return "lift / mover node event (Lifts sync)";
            if (t == "UT_OnPressKey") return "dev key";
            if (c is M_Level) return "level load state: applied by the save/load-state flow, same on every machine";
            if (t.StartsWith("Sequence_")) return "scripted sequence: host-run";
            return "not gated";
        }

        /// <summary>What ClimbTogether 0.3.4 gated: Player-tag trigger zones and run-once player radii, with the 0.3.4 rules.</summary>
        private static bool GatedIn034(MonoBehaviour c, string field, UnityEventBase ev)
        {
            bool zone = c is UT_TriggerZone tz && tz.entityTags != null && Array.IndexOf(tz.entityTags, "Player") >= 0 && (field == "onEnter" || field == "onExit");
            bool radius = c is UT_PlayerTriggerRadius pr && pr.runOnce && field == "enterEvent";
            return (zone || radius) && CloserRules.Closes(ev, CloserRules.Rules.V034);
        }

        private static string Path(Transform t, Transform root)
        {
            var parts = new List<string>();
            for (var x = t; x != null && x != root; x = x.parent) parts.Add(x.name);
            parts.Reverse();
            return parts.Count == 0 ? "(root)" : string.Join("/", parts);
        }
    }
}
