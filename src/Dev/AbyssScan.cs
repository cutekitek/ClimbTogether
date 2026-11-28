using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using ClimbTogether.Networking;
using UnityEngine;
using UnityEngine.Events;

namespace ClimbTogether.Dev
{
    /// <summary>
    /// Dev-only: what chases the players in the Abyss (dev action <c>abyssscan</c>, writes ct-logs/abyssscan.txt).
    /// Runtime: the death mass instance, every live DEN_Face and the local player's region. Static: every level prefab /
    /// gamemode object that contains or references a DEN_Face (spawner prefab fields) or a UT_FaceController, every
    /// UnityEvent call into UT_FaceController / DEN_Face, and every event wired on objects named "*Reformation*".
    /// </summary>
    internal static class AbyssScan
    {
        public static string Runtime()
        {
            var sb = new StringBuilder();
            var f = DEN_DeathFloor.instance;
            sb.Append(f != null
                ? $"mass y {f.transform.position.y:0.0} activeInHierarchy {f.gameObject.activeInHierarchy} active {Game.Entities.MassNet.Active(f)} canKill {Game.Entities.MassNet.CanKill(f)} started {Game.Entities.MassNet.HasStarted(f)} visual {(f.visualRoot != null && f.visualRoot.activeSelf)}"
                : "no mass instance");
            var lp = ENT_Player.GetPlayer();
            if (lp != null)
            {
                ushort id = LevelSpace.ToLocal(lp.transform.position, out _);
                M_Level ml = LevelSpace.TryGetLevel(id, out var t) ? t.GetComponent<M_Level>() : null;
                sb.Append($" | me y {lp.transform.position.y:0.0} level {id} {(ml != null ? ml.name : "?")} region {(ml?.region != null ? ml.region.name + "/'" + ml.region.regionName + "'" : "-")} sub {(ml?.subRegion != null ? ml.subRegion.name : "-")}");
            }
            sb.Append($" | abyss {Game.Entities.MassAbyss.InAbyss} rule {Game.Entities.MassAbyss.Describe()}");
            int n = 0;
            foreach (var face in Resources.FindObjectsOfTypeAll<DEN_Face>())
            {
                if (face == null || !face.gameObject.scene.IsValid()) continue;
                n++;
                sb.Append($" | face '{face.name}' activeInHierarchy {face.gameObject.activeInHierarchy} active {face.active} pos {face.transform.position} target {(face.target != null ? face.target.name : "-")}");
            }
            sb.Append($" | faces {n}");
            return sb.ToString();
        }

        /// <summary>Host: park the mass (inactive: no kill, no rise) at lerp(lowest, highest living player y, f).</summary>
        public static string MassBetween(float f)
        {
            var floor = DEN_DeathFloor.instance;
            if (floor == null) return "no mass";
            float lo = float.MaxValue, hi = float.MinValue;
            foreach (var p in PlayerRegistry.All)
            {
                if (p == null || !p.Alive) continue;
                lo = Mathf.Min(lo, p.Position.y); hi = Mathf.Max(hi, p.Position.y);
            }
            if (lo > hi) return "nobody alive";
            floor.SetActive(false);
            floor.SetHeight(Mathf.Lerp(lo, hi, f));
            var sb = new StringBuilder($"mass parked at y {floor.transform.position.y:0.0} (players y {lo:0.0}..{hi:0.0}):");
            foreach (var p in PlayerRegistry.All)
                if (p != null && p.Alive) sb.Append($" {p} y {p.Position.y:0.0} |dy| {Mathf.Abs(p.Position.y - floor.transform.position.y):0.0};");
            return sb.ToString();
        }

        /// <summary>Dev: stand on the first floor under the spawn point of the first loaded level matching the fragment
        /// (Abyss level spawn points hang in the open air).</summary>
        public static string TpFloor(ENT_Player player, string frag)
        {
            foreach (var kv in LevelSpace.Levels)
            {
                var ml = kv.Value != null ? kv.Value.GetComponent<M_Level>() : null;
                if (ml == null || ml.name.IndexOf(frag, StringComparison.OrdinalIgnoreCase) < 0) continue;
                var spawn = ml.GetSpawnPosition();
                int mask = 0, layer = player.gameObject.layer;
                for (int i = 0; i < 32; i++) if (!Physics.GetIgnoreLayerCollision(layer, i) && i != layer) mask |= 1 << i;
                // rings around the spawn point, each probed straight down (first walkable, clear floor within 60 m)
                for (float r = 0f; r <= 90f; r += 6f)
                    for (int a = 0; a < (r == 0f ? 1 : 12); a++)
                    {
                        float ang = a * Mathf.PI / 6f;
                        var from = spawn + new Vector3(Mathf.Cos(ang) * r, 2f, Mathf.Sin(ang) * r);
                        if (!Physics.Raycast(from, Vector3.down, out var hit, 60f, mask, QueryTriggerInteraction.Ignore) || hit.normal.y < 0.7f) continue;
                        var stand = hit.point + Vector3.up * 1.1f;
                        if (Physics.CheckCapsule(stand + Vector3.up * 0.4f, stand + Vector3.up * 0.9f, 0.35f, mask, QueryTriggerInteraction.Ignore)) continue;
                        player.Teleport(stand);
                        return $"on a floor {r:0} m from / {spawn.y - hit.point.y:0.0} m under the spawn of level {kv.Key} {ml.name} at {stand} ({hit.collider.name})";
                    }
                return $"no floor near the spawn of level {kv.Key} {ml.name}";
            }
            return $"no loaded level matching '{frag}'";
        }

        /// <summary>Distances of every living player to every live face (for the logs).</summary>
        public static string FaceDistances()
        {
            var sb = new StringBuilder();
            foreach (var face in Resources.FindObjectsOfTypeAll<DEN_Face>())
            {
                if (face == null || !face.gameObject.scene.IsValid() || !face.gameObject.activeInHierarchy) continue;
                sb.Append($"face '{face.name}' at {face.transform.position} target {(face.target != null ? face.target.name : "-")}:");
                foreach (var p in PlayerRegistry.All)
                    if (p != null && p.Alive) sb.Append($" {p} {Vector3.Distance(face.transform.position, p.Position):0.0} m;");
            }
            return sb.Length > 0 ? sb.ToString() : "no active face";
        }

        public static string Run()
        {
            var sb = new StringBuilder();
            int hits = 0;
            try
            {
                foreach (var gm in Resources.FindObjectsOfTypeAll<M_Gamemode>())
                {
                    if (gm?.gamemodeObjects == null) continue;
                    foreach (var o in gm.gamemodeObjects) if (o != null) hits += Scan(sb, "gm " + gm.name, o);
                }
                var seen = new HashSet<string>();
                foreach (var lvl in Resources.FindObjectsOfTypeAll<M_Level>())
                {
                    if (lvl == null || lvl.gameObject.scene.IsValid() || !seen.Add(lvl.name)) continue;
                    hits += Scan(sb, $"level {lvl.name} region={(lvl.region != null ? lvl.region.name : "-")}", lvl.gameObject);
                }
                foreach (var face in Resources.FindObjectsOfTypeAll<DEN_Face>())
                    if (face != null && !face.gameObject.scene.IsValid()) sb.Append($"FACE PREFAB {face.transform.root.name}/{face.name}\n");
            }
            catch (Exception e) { sb.Append("error: " + e).Append('\n'); }
            string file = System.IO.Path.Combine(BepInEx.Paths.BepInExRootPath, "ct-logs", "abyssscan.txt");
            System.IO.File.WriteAllText(file, sb.ToString());
            return $"abyssscan: {hits} hits -> {file}";
        }

        private static int Scan(StringBuilder sb, string ctx, GameObject root)
        {
            int n = 0;
            foreach (var mb in root.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (mb == null) continue;
                string path = Path(mb.transform, root.transform) + ":" + mb.GetType().Name;
                if (mb is DEN_Face || mb is UT_FaceController) { sb.Append($"{ctx}: COMPONENT {path} activeSelf={mb.gameObject.activeSelf}\n"); n++; }
                bool named = mb.name.IndexOf("Reformation", StringComparison.OrdinalIgnoreCase) >= 0 || mb.name.IndexOf("Face", StringComparison.Ordinal) >= 0;
                n += Fields(sb, ctx, path, mb, mb.GetType(), 0, named);
            }
            return n;
        }

        private static int Fields(StringBuilder sb, string ctx, string path, object obj, Type t, int depth, bool named)
        {
            if (obj == null || depth > 3) return 0;
            int n = 0;
            for (var tt = t; tt != null && tt != typeof(MonoBehaviour) && tt != typeof(object); tt = tt.BaseType)
                foreach (var fi in tt.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (!fi.IsPublic && fi.GetCustomAttribute<SerializeField>() == null) continue;
                    object v;
                    try { v = fi.GetValue(obj); } catch { continue; }
                    if (v == null) continue;
                    string p = path + "." + fi.Name;
                    if (v is UnityEventBase ev) { n += Event(sb, ctx, p, ev, named); continue; }
                    if (v is UnityEngine.Object uo) { n += Ref(sb, ctx, p, uo); continue; }
                    if (v is IList list && !(v is string))
                    {
                        for (int i = 0; i < list.Count && i < 64; i++)
                        {
                            var e = list[i];
                            if (e is UnityEventBase lev) n += Event(sb, ctx, $"{p}[{i}]", lev, named);
                            else if (e is UnityEngine.Object luo) n += Ref(sb, ctx, $"{p}[{i}]", luo);
                            else if (e != null && e.GetType().IsSerializable && !e.GetType().IsPrimitive && !(e is string))
                                n += Fields(sb, ctx, $"{p}[{i}]", e, e.GetType(), depth + 1, named);
                        }
                        continue;
                    }
                    var vt = v.GetType();
                    if (vt.IsSerializable && !vt.IsPrimitive && !vt.IsEnum && !(v is string) && vt.Namespace != "UnityEngine")
                        n += Fields(sb, ctx, p, v, vt, depth + 1, named);
                }
            return n;
        }

        private static int Ref(StringBuilder sb, string ctx, string path, UnityEngine.Object o)
        {
            GameObject go = o as GameObject ?? (o as Component)?.gameObject;
            if (go == null || go.scene.IsValid()) return 0;   // prefab references only (spawners)
            if (go.GetComponentInChildren<DEN_Face>(true) == null) return 0;
            sb.Append($"{ctx}: PREFAB REF {path} -> {go.name} (DEN_Face)\n");
            return 1;
        }

        private static int Event(StringBuilder sb, string ctx, string path, UnityEventBase ev, bool named)
        {
            int n = 0;
            for (int i = 0; i < ev.GetPersistentEventCount(); i++)
            {
                var target = ev.GetPersistentTarget(i);
                string m = ev.GetPersistentMethodName(i);
                bool face = target is UT_FaceController || target is DEN_Face;
                if (!face && !named) continue;
                sb.Append($"{ctx}: EVENT {path} -> {(target != null ? target.GetType().Name + "@" + target.name : "null")}.{m}\n");
                n++;
            }
            return n;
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
