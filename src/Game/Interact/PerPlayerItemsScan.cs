using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    /// <summary>
    /// Dev tool (action <c>itemscan</c>): walks every level prefab in the asset databases (no instantiation) and
    /// writes where items come from: Item_Objects placed in the prefab (with their UT_SpawnChance gates and
    /// respawn limits) and every component field that references an item prefab or a spawn table with items.
    /// Output: BepInEx/ct-logs/itemscan.txt. Used to find the guaranteed equipment spawns.
    /// </summary>
    public static class PerPlayerItemsScan
    {
        private static readonly Dictionary<Type, FieldInfo[]> _fields = new Dictionary<Type, FieldInfo[]>();

        /// <summary>
        /// Dev (<c>compscan Type</c>): every level prefab and every chamber prefab (M_Chamber reached through a level's
        /// UT_ChamberLoader) containing a component of that type name, with the path and the chamber loader.
        /// </summary>
        public static string Components(string typeName)
        {
            var db = CL_AssetManager.GetFullCombinedAssetDatabase();
            if (db?.levelAssets == null) return "no asset database";
            var sb = new StringBuilder();
            var seenChambers = new HashSet<M_Chamber>();
            void ScanRoot(string label, Transform root)
            {
                foreach (var mb in root.GetComponentsInChildren<MonoBehaviour>(true))
                    if (mb != null && mb.GetType().Name == typeName)
                        sb.Append($"\n  {label}: {Path(mb.transform, root)}");
            }
            foreach (var la in db.levelAssets)
            {
                M_Level lvl = null;
                try { lvl = la?.GetLevel(); } catch { }
                if (lvl == null) continue;
                ScanRoot("level " + lvl.name, lvl.transform);
                foreach (var cl in lvl.GetComponentsInChildren<UT_ChamberLoader>(true))
                {
                    if (cl?.chambers == null) continue;
                    foreach (var ch in cl.chambers)
                    {
                        if (ch == null) continue;
                        if (seenChambers.Add(ch)) ScanRoot($"chamber {ch.name}", ch.transform);
                        sb.Append($"\n  (loader in level {lvl.name}: {Path(cl.transform, lvl.transform)} -> chamber {ch.name})");
                    }
                }
            }
            return sb.ToString();
        }

        public static string Run(string filter)
        {
            var db = CL_AssetManager.GetFullCombinedAssetDatabase();
            if (db?.levelAssets == null) return "no asset database";
            var regionOf = RegionMap(db);
            var sb = new StringBuilder();
            int levels = 0, placed = 0, refs = 0;
            foreach (var la in db.levelAssets)
            {
                M_Level lvl = null;
                try { lvl = la?.GetLevel(); } catch { }
                if (lvl == null) continue;
                if (!string.IsNullOrEmpty(filter) && lvl.name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0
                    && (la.id ?? "").IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                levels++;
                var root = lvl.transform;
                var lines = new List<string>();
                foreach (var io in root.GetComponentsInChildren<Item_Object>(true))
                {
                    placed++;
                    var it = io.itemData;
                    lines.Add($"  PLACED {it?.prefabName} '{it?.itemName}' path={Path(io.transform, root)} active={ActiveInPrefab(io.transform, root)} gates={Gates(io.transform, root)} respawnLimit={(it != null ? it.respawnLimit + "/" + it.respawnLimitFlagID : "-")} tags={(it?.itemTags != null ? string.Join(",", it.itemTags) : "")} canPickup={io.canPickup}");
                }
                foreach (var mb in root.GetComponentsInChildren<MonoBehaviour>(true))
                {
                    if (mb == null || mb is Item_Object) continue;
                    foreach (var f in FieldsOf(mb.GetType()))
                    {
                        object v;
                        try { v = f.GetValue(mb); } catch { continue; }
                        var found = new List<string>();
                        Collect(v, root, found, 0);
                        if (found.Count == 0) continue;
                        refs++;
                        lines.Add($"  REF {mb.GetType().Name}.{f.Name} on {Path(mb.transform, root)} active={ActiveInPrefab(mb.transform, root)} gates={Gates(mb.transform, root)} -> {string.Join(" | ", found)}");
                    }
                }
                if (lines.Count == 0) continue;
                regionOf.TryGetValue(la.id ?? "", out var reg);
                sb.Append($"LEVEL {la.id} prefab={lvl.name} region={reg ?? (la.region != null ? la.region.name + "/" + la.subregion?.name : "?")} safeArea={lvl.safeArea} tags={(lvl.tags != null ? string.Join(",", lvl.tags) : "")}\n");
                foreach (var l in lines) sb.Append(l).Append('\n');
            }
            if (string.IsNullOrEmpty(filter)) sb.Append(RegionDump(db));
            string dir = System.IO.Path.Combine(BepInEx.Paths.BepInExRootPath, "ct-logs");
            System.IO.Directory.CreateDirectory(dir);
            string file = System.IO.Path.Combine(dir, "itemscan.txt");
            System.IO.File.WriteAllText(file, sb.ToString());
            return $"scanned {levels} level prefabs: {placed} placed items, {refs} item references -> {file}";
        }

        private static Dictionary<string, string> RegionMap(WKAssetDatabase db)
        {
            var map = new Dictionary<string, string>();
            if (db.subRegionAssets != null)
                foreach (var s in db.subRegionAssets)
                {
                    if (s == null) continue;
                    var ids = new List<string>();
                    CollectHolders(s, ids, 0);
                    foreach (var id in ids) if (!map.ContainsKey(id)) map[id] = "sub:" + s.name + "(" + s.subregionName + ")";
                }
            if (db.regionAssets != null)
                foreach (var r in db.regionAssets)
                {
                    if (r == null) continue;
                    var ids = new List<string>();
                    CollectHolders(r, ids, 0);
                    foreach (var id in ids) map[id] = (map.TryGetValue(id, out var sub) ? sub + " " : "") + "reg:" + r.name;
                }
            return map;
        }

        /// <summary>Region → subregion groups, start levels and transitions; subregion → start/end level ids.</summary>
        private static string RegionDump(WKAssetDatabase db)
        {
            var sb = new StringBuilder("\n==== regions ====\n");
            string Ids(IEnumerable<M_Level.LevelAssetHolder> hs) { var l = new List<string>(); if (hs != null) foreach (var h in hs) if (h != null) l.Add(h.id); return string.Join(",", l); }
            if (db.regionAssets != null)
                foreach (var r in db.regionAssets)
                {
                    if (r == null) continue;
                    sb.Append($"REGION {r.name} '{r.regionName}' order={r.regionOrder} start=[{Ids(r.startLevelReferences)}] next={(r.nextRegion != null ? r.nextRegion.name : "-")}\n");
                    if (r.subregionGroups != null)
                        foreach (var g in r.subregionGroups)
                        {
                            var names = new List<string>();
                            if (g?.subregions != null) foreach (var s in g.subregions) if (s != null) names.Add(s.name);
                            sb.Append($"  group {g?.name}: {string.Join(",", names)}\n");
                        }
                    if (r.transitionLevels != null)
                        foreach (var tl in r.transitionLevels)
                            if (tl != null) sb.Append($"  transition from {tl.fromRegion}: levels=[{Ids(tl.levelReferences)}] region={(tl.transitionRegion != null ? tl.transitionRegion.name : "-")} sub={(tl.transitionSubRegion != null ? tl.transitionSubRegion.name : "-")}\n");
                }
            if (db.subRegionAssets != null)
                foreach (var s in db.subRegionAssets)
                {
                    if (s == null) continue;
                    var all = new List<string>();
                    CollectHolders(s, all, 0);
                    sb.Append($"SUBREGION {s.name} '{s.subregionName}' levels=[{string.Join(",", all)}]\n");
                }
            if (db.gamemodeAssets != null)
                foreach (var gm in db.gamemodeAssets)
                {
                    if (gm == null || gm.regions == null) continue;
                    var names = new List<string>();
                    foreach (var r in gm.regions) if (r != null) names.Add(r.name);
                    sb.Append($"GAMEMODE {gm.name}: {string.Join(",", names)}\n");
                    if (gm.startItems != null && gm.startItems.Count > 0)
                    {
                        var si = new List<string>();
                        foreach (var s in gm.startItems) if (s != null) si.Add(s.itemid);
                        sb.Append($"  startItems (bag): {string.Join(",", si)}\n");
                    }
                    if (gm.gamemodeObjects != null)
                        foreach (var go in gm.gamemodeObjects)
                        {
                            if (go == null) continue;
                            foreach (var mb in go.GetComponentsInChildren<MonoBehaviour>(true))
                            {
                                if (mb == null) continue;
                                foreach (var f in FieldsOf(mb.GetType()))
                                {
                                    object v; try { v = f.GetValue(mb); } catch { continue; }
                                    var found = new List<string>();
                                    Collect(v, go.transform, found, 0);
                                    if (found.Count > 0) sb.Append($"  gamemodeObject {go.name}: {mb.GetType().Name}.{f.Name} on {Path(mb.transform, go.transform)} -> {string.Join(" | ", found)}\n");
                                }
                            }
                        }
                }
            return sb.ToString();
        }

        private static void CollectHolders(object o, List<string> ids, int depth)
        {
            if (o == null || depth > 4) return;
            if (o is M_Level.LevelAssetHolder h) { if (h.id != null) ids.Add(h.id); return; }
            if (o is string || o is UnityEngine.Object && depth > 0) return;
            if (o is IEnumerable e) { foreach (var x in e) CollectHolders(x, ids, depth + 1); return; }
            var t = o.GetType();
            if (t.IsPrimitive || t.IsEnum) return;
            foreach (var f in FieldsOf(t))
            {
                if (f.FieldType.IsPrimitive || f.FieldType == typeof(string)) continue;
                object v; try { v = f.GetValue(o); } catch { continue; }
                CollectHolders(v, ids, depth + 1);
            }
        }

        private static FieldInfo[] FieldsOf(Type t)
        {
            if (_fields.TryGetValue(t, out var fs)) return fs;
            var list = new List<FieldInfo>();
            for (var c = t; c != null && c != typeof(MonoBehaviour) && c != typeof(object); c = c.BaseType)
                foreach (var f in c.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (!f.IsPublic && f.GetCustomAttribute<SerializeField>() == null && f.GetCustomAttribute<SerializeReference>() == null) continue;
                    list.Add(f);
                }
            return _fields[t] = list.ToArray();
        }

        /// <summary>Item prefabs referenced by a field value (prefab assets outside the level, spawn tables, nested lists).</summary>
        private static void Collect(object v, Transform root, List<string> found, int depth)
        {
            if (v == null || depth > 3) return;
            switch (v)
            {
                case GameObject go:
                    if (go != null && !go.transform.IsChildOf(root) && go.GetComponent<Item_Object>() != null) found.Add(go.GetComponent<Item_Object>().itemData?.prefabName ?? go.name);
                    return;
                case Item_Object io:
                    if (io != null && !io.transform.IsChildOf(root)) found.Add(io.itemData?.prefabName ?? io.name);
                    return;
                case SpawnTable st:
                    if (st == null || st.spawnList == null) return;
                    var inTable = new List<string>();
                    foreach (var a in st.spawnList)
                        if (a?.prefabs != null)
                            foreach (var p in a.prefabs)
                                if (p != null && p.GetComponent<Item_Object>() != null) inTable.Add($"{a.name}:{p.GetComponent<Item_Object>().itemData?.prefabName}@{a.spawnSettings?.spawnChance:F2}");
                    if (inTable.Count > 0) found.Add("table " + st.name + "[" + string.Join(",", inTable) + "]");
                    return;
                case string _:
                    return;
                case UnityEngine.Object _:
                    return;
                case IEnumerable e:
                    foreach (var x in e) Collect(x, root, found, depth + 1);
                    return;
            }
            var t = v.GetType();
            if (t.IsPrimitive || t.IsEnum || !t.IsClass) return;
            if (t.GetCustomAttribute<SerializableAttribute>() == null) return;
            foreach (var f in FieldsOf(t))
            {
                object x; try { x = f.GetValue(v); } catch { continue; }
                Collect(x, root, found, depth + 1);
            }
        }

        /// <summary>Dev: where do the active world items around a point hang in the scene (path, components per node)?</summary>
        public static string Origins(Vector3 around, string fragment, float radius)
        {
            var sb = new StringBuilder();
            foreach (var io in UnityEngine.Object.FindObjectsByType<Item_Object>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (io == null || io.itemData == null) continue;
                if (fragment.Length > 0 && io.itemData.prefabName.IndexOf(fragment, StringComparison.OrdinalIgnoreCase) < 0) continue;
                if ((io.transform.position - around).sqrMagnitude > radius * radius) continue;
                var no = io.GetComponent<NetObject>();
                sb.Append($"\n  {io.itemData.prefabName} {(no != null && no.IsRegistered ? no.Id.ToString() : "unreg")} at {io.transform.position} active={io.gameObject.activeInHierarchy} inv={io.itemData.inventory != null} kin={(io.GetComponent<Rigidbody>() != null && io.GetComponent<Rigidbody>().isKinematic)} tags={(io.itemData.itemTags != null ? string.Join(",", io.itemData.itemTags) : "")}: ");
                int depth = 0;
                for (var t = io.transform.parent; t != null && depth < 8; t = t.parent, depth++)
                {
                    var comps = new List<string>();
                    foreach (var c in t.GetComponents<Component>()) if (c != null && !(c is Transform)) comps.Add(c.GetType().Name);
                    sb.Append(t.name).Append(comps.Count > 0 ? "[" + string.Join(",", comps) + "]" : "").Append(" <- ");
                }
            }
            return sb.ToString();
        }

        internal static string Path(Transform t, Transform root)
        {
            var parts = new List<string>();
            for (var c = t; c != null && c != root; c = c.parent) parts.Add(c.name);
            parts.Reverse();
            return string.Join("/", parts);
        }

        private static bool ActiveInPrefab(Transform t, Transform root)
        {
            for (var c = t; c != null; c = c.parent) { if (!c.gameObject.activeSelf) return false; if (c == root) break; }
            return true;
        }

        /// <summary>UT_SpawnChance / flip markers on the object or its ancestors.</summary>
        private static string Gates(Transform t, Transform root)
        {
            var g = new List<string>();
            for (var c = t; c != null && c != root; c = c.parent)
            {
                var sc = c.GetComponent<UT_SpawnChance>();
                if (sc != null && sc.spawnSettings != null)
                {
                    var s = sc.spawnSettings;
                    var extra = new StringBuilder();
                    if (s.useFlags) extra.Append($" flags+[{string.Join(",", s.flagWhitelist ?? new List<string>())}]-[{string.Join(",", s.flagBlacklist ?? new List<string>())}]");
                    if (s.useProgressionUnlock) extra.Append(" unlock=" + s.unlockName);
                    if (s.useDifficulty) extra.Append(" diff");
                    if (s.useHardMode) extra.Append(s.hardModeOnly ? " hardOnly" : " hard");
                    if (s.useStats || s.checkStatList) extra.Append(" stats");
                    if (s.settingModules != null && s.settingModules.Count > 0) extra.Append(" modules=" + s.settingModules.Count);
                    g.Add($"chance({c.name}:{s.spawnChance * s.chanceMultiplier:F2}{extra}{(sc.checkOnStart ? "" : " manual")})");
                }
                if (c.name.Contains("flip:")) g.Add(c.name);
            }
            return g.Count == 0 ? "none" : string.Join(" ", g);
        }
    }
}
