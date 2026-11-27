using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Events;

namespace ClimbTogether.Dev
{
    /// <summary>
    /// Dev-only static analysis for forced group transits (Hadal Diver): lists every level prefab with a branch generator,
    /// teleporter, seamless teleporter, soft-parent zone, Hadal Diver / controller, and for levels matching a filter dumps
    /// every component's UnityEvent wiring, animator clip events and the Hadal Diver's segment events.
    /// Written to BepInEx/ct-logs/diverscan.txt (dev action <c>diverscan [filter]</c>).
    /// </summary>
    internal static class DiverScan
    {
        private static FieldInfo _fGroup, _fCalls, _fTarget, _fMethod, _fArgs, _fMode;
        private static readonly HashSet<M_Chamber> _chambers = new HashSet<M_Chamber>();
        private static FieldInfo _aObj, _aInt, _aFloat, _aString, _aBool;

        public static string Run(string filter)
        {
            if (string.IsNullOrEmpty(filter)) filter = "Diver";
            var sb = new StringBuilder();
            int levels = 0, hits = 0;
            try
            {
                foreach (var b in Resources.FindObjectsOfTypeAll<M_GenerationBranch>())
                {
                    if (b == null) continue;
                    sb.Append($"BRANCH {b.name} id={b.id} type={b.generationType} end={b.branchEnd} n={b.levelsToGenerate} playlist=[");
                    if (b.playlistLevels != null) foreach (var l in b.playlistLevels) sb.Append(l != null ? l.name : "null").Append(',');
                    sb.Append("] assets=[");
                    if (b.playlistLevelAssets != null) foreach (var l in b.playlistLevelAssets) sb.Append(l != null ? l.id : "null").Append(',');
                    sb.Append("] regions=[");
                    if (b.regions != null) foreach (var r in b.regions) sb.Append(r != null ? r.name : "null").Append(',');
                    sb.Append("]\n");
                }
                var seen = new HashSet<string>();
                foreach (var lvl in Resources.FindObjectsOfTypeAll<M_Level>())
                {
                    if (lvl == null || lvl.gameObject.scene.IsValid() || !seen.Add(lvl.name)) continue;
                    levels++;
                    var root = lvl.gameObject;
                    var lsb = new StringBuilder();
                    foreach (var g in root.GetComponentsInChildren<UT_BranchGenerator>(true))
                    {
                        lsb.Append($"  GENERATOR {Path(g.transform, root.transform)} teleport={g.teleportPlayerIntoBranch} switch={g.switchToBranchAfterGenerating} deleteRoot={g.deleteRootBranch} deleteRootLevel={g.deleteRootLevelAfterTeleporting} unparentDestroy={g.unparentAndDestroyAfterSwitch} start={(g.startTransform != null ? Path(g.startTransform, root.transform) : "-")} branches=[");
                        if (g.branch != null) foreach (var b in g.branch) lsb.Append(b != null ? b.name + "/" + b.id : "null").Append(',');
                        lsb.Append("]\n");
                    }
                    foreach (var t in root.GetComponentsInChildren<UT_Teleport>(true))
                        lsb.Append($"  TELEPORT {Path(t.transform, root.transform)} locator={t.useTargetLocator}:{t.targetLocatorID} target={(t.target != null ? Path(t.target, root.transform) : "-")} offset={t.offset} checkpoint={t.adjustPlayerTravelCheckpoint}\n");
                    foreach (var t in root.GetComponentsInChildren<UT_SeamlessTeleporter>(true))
                        lsb.Append($"  SEAMLESS {Path(t.transform, root.transform)} dest={(t.destinationTransform != null ? Path(t.destinationTransform, root.transform) : "-")} bounds={t.bounds}\n");
                    foreach (var t in root.GetComponentsInChildren<DEN_HadalDiver>(true))
                        lsb.Append($"  HADALDIVER {Path(t.transform, root.transform)} softStart={t.startSoftParentEnabled} blockers={t.startBodyBlockers}\n");
                    foreach (var t in root.GetComponentsInChildren<UT_HadalDiverController>(true))
                        lsb.Append($"  DIVERCONTROLLER {Path(t.transform, root.transform)}\n");
                    foreach (var t in root.GetComponentsInChildren<UT_SoftParentZone>(true))
                        lsb.Append($"  SOFTPARENTZONE {Path(t.transform, root.transform)} bounds={t.bounds} type={t.updateType}\n");
                    foreach (var t in root.GetComponentsInChildren<UT_Locator>(true))
                        if (t.locatorID != null && (t.locatorID.IndexOf("hadal", StringComparison.OrdinalIgnoreCase) >= 0 || t.locatorID.IndexOf("diver", StringComparison.OrdinalIgnoreCase) >= 0 || t.locatorID.IndexOf("teleport", StringComparison.OrdinalIgnoreCase) >= 0))
                            lsb.Append($"  LOCATOR {Path(t.transform, root.transform)} id={t.locatorID}\n");
                    bool detail = lvl.name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0
                                  || (lvl.subRegion != null && lvl.subRegion.name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0);
                    if (lsb.Length == 0 && !detail) continue;
                    hits++;
                    sb.Append($"LEVEL {lvl.name} region={(lvl.region != null ? lvl.region.name : "-")} sub={(lvl.subRegion != null ? lvl.subRegion.name : "-")} safe={lvl.safeArea}\n").Append(lsb);
                    if (detail) Dump(sb, root);
                }
                foreach (var d in Resources.FindObjectsOfTypeAll<DEN_HadalDiver>())
                {
                    if (d == null || d.gameObject.scene.IsValid() || d.segmentGroups == null) continue;
                    sb.Append($"DIVER PREFAB {d.name}\n");
                    Dump(sb, d.gameObject);
                    foreach (var g in d.segmentGroups)
                        if (g?.segmentPrefabs != null)
                            foreach (var s in g.segmentPrefabs)
                                if (s != null) { sb.Append($" SEGMENT {g.id} {s.name}\n"); Dump(sb, s.gameObject); }
                }
                foreach (var c in new List<M_Chamber>(_chambers))
                {
                    sb.Append($"CHAMBER PREFAB {c.name} spawn={(c.playerSpawn != null ? Path(c.playerSpawn, c.transform) + " " + (c.playerSpawn.position - c.transform.position) : "-")}\n");
                    Dump(sb, c.gameObject);
                }
                _chambers.Clear();
                sb.Insert(0, $"diverscan: {levels} level prefabs, {hits} listed, filter '{filter}'\n");
            }
            catch (Exception e) { sb.Append("ERROR " + e); }
            string dir = System.IO.Path.Combine(BepInEx.Paths.BepInExRootPath, "ct-logs");
            System.IO.Directory.CreateDirectory(dir);
            string file = System.IO.Path.Combine(dir, "diverscan.txt");
            System.IO.File.WriteAllText(file, sb.ToString());
            return $"{hits} levels -> {file}";
        }

        private static void Dump(StringBuilder sb, GameObject root)
        {
            foreach (var mb in root.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (mb == null) continue;
                string path = Path(mb.transform, root.transform) + ":" + mb.GetType().Name;
                var esb = new StringBuilder();
                ScanFields(esb, path, mb, mb.GetType(), 0);
                string extra = "";
                if (mb is UT_TriggerZone tz) extra = $" runOnce={tz.runOnce} tags=[{string.Join(",", tz.entityTags ?? new string[0])}] ignore=[{string.Join(",", tz.ignoreTags ?? new string[0])}]";
                else if (mb is UT_PlayerTriggerRadius pr) extra = $" radius={pr.playerVicinity} runOnce={pr.runOnce}";
                else if (mb is UT_PlayerForceMover fm) extra = $" mover active={fm.active} grav={fm.activePlayerGravity} pull={fm.playerPullForce} drag={fm.playerDragMultiplier} limit={fm.limitByDistance}:{fm.distanceLimit} target={(fm.targetPoint != null ? fm.targetPoint.name : "-")}";
                else if (mb is UT_ChamberLoader cl)
                {
                    extra = $" chamber hide={cl.hideWorldOnLoad} tpSpawn={cl.teleportPlayerToChamberSpawn} destroyOnExit={cl.destroyChamberOnExit} chambers=[";
                    if (cl.chambers != null) foreach (var c in cl.chambers) { extra += (c != null ? c.name : "null") + ","; if (c != null) _chambers.Add(c); }
                    extra += "]";
                }
                if (esb.Length > 0 || extra.Length > 0 || mb is UT_Locator)
                {
                    sb.Append($"  * {path} active={mb.gameObject.activeSelf}{extra} pos={(mb.transform.position - root.transform.position)}");
                    if (mb is UT_Locator loc) sb.Append($" locatorID={loc.locatorID}");
                    var col = mb.GetComponent<Collider>();
                    if (col != null) sb.Append($" collider={col.GetType().Name} trigger={col.isTrigger} bounds={col.bounds.size}");
                    sb.Append('\n').Append(esb);
                }
            }
            foreach (var an in root.GetComponentsInChildren<Animator>(true))
            {
                if (an == null) continue;
                sb.Append($"  * animator {Path(an.transform, root.transform)} controller={(an.runtimeAnimatorController != null ? an.runtimeAnimatorController.name : "-")} comps=[");
                foreach (var c in an.GetComponents<MonoBehaviour>()) if (c != null) sb.Append(c.GetType().Name).Append(',');
                sb.Append("] params=[");
                try { foreach (var p in an.parameters) sb.Append(p.name).Append(':').Append(p.type).Append(','); } catch { }
                sb.Append("] clips=[");
                try
                {
                    if (an.runtimeAnimatorController != null)
                        foreach (var c in an.runtimeAnimatorController.animationClips)
                        {
                            if (c == null) continue;
                            sb.Append(c.name).Append($"({c.length:0.##}s){{");
                            foreach (var e in c.events) sb.Append($"{e.time:0.##}:{e.functionName}({e.stringParameter}|{e.floatParameter}|{e.intParameter}|{(e.objectReferenceParameter != null ? e.objectReferenceParameter.name : "")}),");
                            sb.Append("},");
                        }
                }
                catch { }
                sb.Append("]\n");
            }
        }

        private static void ScanFields(StringBuilder sb, string path, object obj, Type t, int depth)
        {
            if (obj == null || depth > 4) return;
            for (var tt = t; tt != null && tt != typeof(MonoBehaviour) && tt != typeof(object); tt = tt.BaseType)
                foreach (var f in tt.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (!f.IsPublic && f.GetCustomAttribute<SerializeField>() == null) continue;
                    var ft = f.FieldType;
                    object v;
                    try { v = f.GetValue(obj); } catch { continue; }
                    if (v == null) continue;
                    if (v is UnityEventBase ev) ScanEvent(sb, path + "." + f.Name, ev);
                    else if (typeof(UnityEngine.Object).IsAssignableFrom(ft) || ft.IsPrimitive || ft == typeof(string) || ft.IsEnum) continue;
                    else if (v is IList list)
                    {
                        var et = ft.IsArray ? ft.GetElementType() : (ft.IsGenericType ? ft.GetGenericArguments()[0] : null);
                        if (et == null || typeof(UnityEngine.Object).IsAssignableFrom(et) || et.IsPrimitive || et == typeof(string) || et.IsEnum) continue;
                        for (int i = 0; i < list.Count && i < 64; i++)
                            if (list[i] != null) ScanFields(sb, $"{path}.{f.Name}[{i}]", list[i], list[i].GetType(), depth + 1);
                    }
                    else if (ft.IsClass && ft.GetCustomAttribute<SerializableAttribute>() != null)
                        ScanFields(sb, path + "." + f.Name, v, ft, depth + 1);
                }
        }

        private static void ScanEvent(StringBuilder sb, string path, UnityEventBase ev)
        {
            IList calls = Calls(ev);
            if (calls == null) return;
            for (int i = 0; i < calls.Count; i++)
            {
                var c = calls[i];
                if (c == null) continue;
                var target = _fTarget.GetValue(c) as UnityEngine.Object;
                string method = _fMethod.GetValue(c) as string ?? "";
                string tname = target == null ? "null" : target is Component tc ? $"{tc.GetType().Name}@{tc.name}" : $"{target.GetType().Name}@{target.name}";
                sb.Append($"    {path} -> {tname}.{method}({Arg(c)})\n");
            }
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

        private static string Path(Transform t, Transform root)
        {
            var parts = new List<string>();
            for (var x = t; x != null && x != root; x = x.parent) parts.Add(x.name);
            parts.Reverse();
            return parts.Count == 0 ? "." : string.Join("/", parts);
        }
    }
}
