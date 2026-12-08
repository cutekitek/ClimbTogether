using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using ClimbTogether.Game.Interact;
using UnityEngine;
using UnityEngine.Events;

namespace ClimbTogether.Dev
{
    internal static class BlockerScan
    {
        private sealed class Row
        {
            public string Level, Path, Source, Kind, Gate;
            public List<string> Hits;
        }

        public static string Run()
        {
            var levels = DoorCloserScan.CollectLevels(out string dbInfo);
            var rows = new List<Row>();
            foreach (var kv in levels.OrderBy(k => k.Key, StringComparer.Ordinal))
                ScanRoot(kv.Key, kv.Value, rows);

            var sb = new StringBuilder();
            sb.Append($"blockers: {levels.Count} prefabs ({dbInfo}); {rows.Count} event sources with passage-blocking calls\n");
            sb.Append("by category (category : rows, rows gated by Doors):\n");
            foreach (var g in rows.SelectMany(r => r.Hits.Select(h => (cat: h.Substring(0, h.IndexOf(':')), r))).GroupBy(x => x.cat).OrderByDescending(g => g.Count()))
                sb.Append($"  {g.Key}: {g.Count()} ({g.Count(x => x.r.Gate != null)} gated)\n");
            sb.Append("by source kind (kind : rows, gated):\n");
            foreach (var g in rows.GroupBy(r => r.Kind).OrderByDescending(g => g.Count()))
                sb.Append($"  {g.Key}: {g.Count()} ({g.Count(r => r.Gate != null)} gated)\n");
            sb.Append("rows: level | object path | kind | source | gated now | hits\n");
            foreach (var r in rows.OrderBy(r => r.Gate != null).ThenBy(r => r.Level, StringComparer.Ordinal))
                sb.Append($"{r.Level} | {r.Path} | {r.Kind} | {r.Source} | {r.Gate ?? "NO"} | {string.Join("; ", r.Hits)}\n");

            string dir = System.IO.Path.Combine(BepInEx.Paths.BepInExRootPath, "ct-logs");
            System.IO.Directory.CreateDirectory(dir);
            string file = System.IO.Path.Combine(dir, "blockers.txt");
            System.IO.File.WriteAllText(file, sb.ToString());
            return $"{levels.Count} prefabs, {rows.Count} sources, ungated {rows.Count(r => r.Gate == null)} -> {file}";
        }

        private static void ScanRoot(string levelName, GameObject root, List<Row> rows)
        {
            foreach (var c in root.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (c == null) continue;
                foreach (var (field, ev) in DoorCloserScan.EventsOf(c))
                {
                    var hits = new List<string>();
                    Walk(ev, 0, hits);
                    if (hits.Count == 0) continue;
                    rows.Add(new Row
                    {
                        Level = levelName,
                        Path = DevArgs.PathFrom(c.transform, root.transform, "(root)"),
                        Source = c.GetType().Name + "." + field,
                        Kind = DoorCloserScan.KindOf(c, field, false),
                        Gate = Doors.GateKindOf(c, field),
                        Hits = hits,
                    });
                }
            }
        }

        private static void Walk(UnityEventBase ev, int depth, List<string> hits)
        {
            if (ev == null || depth > 6) return;
            int n = ev.GetPersistentEventCount();
            for (int i = 0; i < n; i++)
            {
                var target = ev.GetPersistentTarget(i);
                string m = ev.GetPersistentMethodName(i) ?? "";
                if (target == null) continue;
                string what = Blocking(ev, i, target, m);
                if (what != null) { if (!hits.Contains(what)) hits.Add(what); continue; }
                foreach (var sub in CloserRules.Relayed(ev, i, target, m, CloserRules.Rules.Current))
                    Walk(sub, depth + 1, hits);
            }
        }

        private static string Blocking(UnityEventBase ev, int i, UnityEngine.Object target, string m)
        {
            switch (target)
            {
                case DEN_Deathwall dw when m == "ForceStart":
                    return $"deathwall-start: {dw.name}(cutscene={dw.cutscene}, speed={dw.speed})";
                case UT_Door d when m == "Open" && d.GetComponent<DEN_Deathwall>() != null:
                    return $"deathwall-door-open: {d.name}";
                case Clickable cl when (m == "SetLocked" && UnityEventArgs.Bool(ev, i)) || (m == "SetInteractable" && !UnityEventArgs.Bool(ev, i)):
                    return $"control-lock: {cl.GetType().Name}@{target.name}.{m}";
                case GameObject go when m == "SetActive" && UnityEventArgs.Bool(ev, i):
                {
                    string why = BlockerKind(go);
                    return why != null ? $"blocker-on: {go.name}({why})" : null;
                }
            }
            return null;
        }

        private static string BlockerKind(GameObject go)
        {
            if (go.GetComponentInChildren<DEN_Deathwall>(true) != null) return "deathwall";
            if (go.GetComponentInChildren<UT_Door>(true) != null) return "door";
            foreach (var col in go.GetComponentsInChildren<Collider>(true))
            {
                if (col.isTrigger) continue;
                var r = col.GetComponent<Renderer>();
                if (r == null || !r.enabled) return "invisible collider " + col.name;
            }
            if (go.name.IndexOf("block", StringComparison.OrdinalIgnoreCase) >= 0) return "named blocker";
            return null;
        }
    }
}
