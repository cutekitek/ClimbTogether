using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Events;

namespace ClimbTogether.Dev
{
    /// <summary>
    /// Dev-only search through the loaded game data (dev actions <c>findtext</c>, <c>leveldump</c>):
    /// <list type="bullet">
    /// <item><c>findtext FRAG</c>: every level prefab object, component string field, UnityEvent call / string argument and
    /// ScriptableObject string field containing FRAG (case-insensitive) -> ct-logs/findtext.txt.</item>
    /// <item><c>leveldump LEVEL [PATH]</c>: the full hierarchy of the first level prefab whose name contains LEVEL (or the
    /// subtree whose path contains PATH): active flags, components and the persistent UnityEvent wiring of every
    /// component -> ct-logs/leveldump-LEVEL.txt.</item>
    /// </list>
    /// </summary>
    internal static class LevelProbe
    {
        private const BindingFlags Inst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        internal static IEnumerable<M_Level> LevelPrefabs()
        {
            var seen = new HashSet<string>();
            foreach (var lvl in Resources.FindObjectsOfTypeAll<M_Level>())
                if (lvl != null && !lvl.gameObject.scene.IsValid() && seen.Add(lvl.name)) yield return lvl;
        }

        internal static string OutFile(string name)
        {
            string dir = System.IO.Path.Combine(BepInEx.Paths.BepInExRootPath, "ct-logs");
            System.IO.Directory.CreateDirectory(dir);
            return System.IO.Path.Combine(dir, name);
        }

        public static string FindText(string frag)
        {
            if (string.IsNullOrEmpty(frag)) return "usage: findtext FRAG";
            var sb = new StringBuilder();
            int hits = 0, levels = 0;
            foreach (var lvl in LevelPrefabs())
            {
                levels++;
                if (Has(lvl.name, frag)) { sb.Append($"LEVEL {lvl.name}\n"); hits++; }
                foreach (var t in lvl.GetComponentsInChildren<Transform>(true))
                {
                    if (t != lvl.transform && Has(t.name, frag)) { sb.Append($"OBJ   {lvl.name} :: {Path(t, lvl.transform)}\n"); hits++; }
                    foreach (var c in t.GetComponents<Component>())
                    {
                        if (c == null || c is Transform) continue;
                        hits += ScanFields(sb, c, frag, $"{lvl.name} :: {Path(t, lvl.transform)} [{c.GetType().Name}]");
                    }
                }
            }
            foreach (var so in Resources.FindObjectsOfTypeAll<ScriptableObject>())
            {
                if (so == null) continue;
                if (Has(so.name, frag)) { sb.Append($"ASSET {so.GetType().Name} '{so.name}'\n"); hits++; }
                hits += ScanFields(sb, so, frag, $"asset {so.GetType().Name} '{so.name}'");
            }
            sb.Insert(0, $"findtext '{frag}': {hits} hits in {levels} level prefabs + scriptable objects\n");
            string file = OutFile("findtext.txt");
            System.IO.File.WriteAllText(file, sb.ToString());
            return $"{hits} hits -> {file}";
        }

        private static int ScanFields(StringBuilder sb, UnityEngine.Object c, string frag, string where)
        {
            int hits = 0;
            try
            {
                for (var type = c.GetType(); type != null && type != typeof(MonoBehaviour) && type != typeof(ScriptableObject) && type != typeof(Component); type = type.BaseType)
                    foreach (var f in type.GetFields(Inst | BindingFlags.DeclaredOnly))
                    {
                        object v;
                        try { v = f.GetValue(c); } catch { continue; }
                        if (v is string s) { if (Has(s, frag)) { sb.Append($"FIELD {where}.{f.Name} = \"{s}\"\n"); hits++; } }
                        else if (v is UnityEventBase ev)
                        {
                            for (int i = 0; i < ev.GetPersistentEventCount(); i++)
                            {
                                string arg = StringArg(ev, i);
                                if (Has(ev.GetPersistentMethodName(i), frag) || Has(arg, frag))
                                { sb.Append($"EVENT {where}.{f.Name}[{i}] {Call(ev, i)}\n"); hits++; }
                            }
                        }
                        else if (v is System.Collections.IList list && !(v is Array arr && arr.Rank > 1))
                        {
                            int n = 0;
                            foreach (var o in list) { if (o is string ls && Has(ls, frag)) { sb.Append($"FIELD {where}.{f.Name}[{n}] = \"{ls}\"\n"); hits++; } if (++n > 200) break; }
                        }
                    }
                // TextMeshPro / UI text without referencing the assemblies
                var tp = c.GetType().GetProperty("text", BindingFlags.Instance | BindingFlags.Public);
                if (tp != null && tp.PropertyType == typeof(string) && c is Component)
                {
                    string s = null;
                    try { s = tp.GetValue(c) as string; } catch { }
                    if (Has(s, frag)) { sb.Append($"TEXT  {where} = \"{s}\"\n"); hits++; }
                }
            }
            catch (Exception e) { sb.Append($"ERR   {where}: {e.Message}\n"); }
            return hits;
        }

        /// <summary>Dev: every serialized field of the ScriptableObjects whose name contains the fragment (lists by element name).</summary>
        public static string AssetDump(string frag)
        {
            var sb = new StringBuilder();
            int n = 0;
            foreach (var so in Resources.FindObjectsOfTypeAll<ScriptableObject>())
            {
                if (so == null || !Has(so.name, frag)) continue;
                n++;
                sb.Append($"ASSET {so.GetType().Name} '{so.name}'\n");
                for (var type = so.GetType(); type != null && type != typeof(ScriptableObject); type = type.BaseType)
                    foreach (var f in type.GetFields(Inst | BindingFlags.DeclaredOnly))
                    {
                        object v; try { v = f.GetValue(so); } catch { continue; }
                        sb.Append($"  {f.Name} = {Show(v)}\n");
                    }
            }
            string file = OutFile("assetdump.txt");
            System.IO.File.WriteAllText(file, sb.ToString());
            return $"{n} assets -> {file}";
        }

        private static string Show(object v, int depth = 0)
        {
            switch (v)
            {
                case null: return "null";
                case UnityEngine.Object o: return o != null ? o.name : "null";
                case string s: return "\"" + s + "\"";
                case System.Collections.IList list:
                {
                    var sb = new StringBuilder("[");
                    int i = 0;
                    foreach (var e in list) { if (i++ > 0) sb.Append(", "); if (i > 80) { sb.Append("..."); break; } sb.Append(Show(e, depth + 1)); }
                    return sb.Append(']').ToString();
                }
                default:
                    var t = v.GetType();
                    if (depth < 4 && !t.IsPrimitive && !t.IsEnum && t.Assembly == typeof(M_Level).Assembly)
                    {
                        var sb = new StringBuilder("{");
                        foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public)) { object fv; try { fv = f.GetValue(v); } catch { continue; } sb.Append(f.Name).Append('=').Append(Show(fv, depth + 1)).Append(' '); }
                        return sb.Append('}').ToString();
                    }
                    return v.ToString();
            }
        }

        public static string Dump(string levelFrag, string pathFrag)
        {
            M_Level lvl = null;
            foreach (var l in LevelPrefabs())
                if (Has(l.name, levelFrag) && (lvl == null || l.name.Length < lvl.name.Length)) lvl = l;
            if (lvl == null) return "no level prefab matching " + levelFrag;
            var sb = new StringBuilder();
            sb.Append($"LEVEL {lvl.name}\n");
            DumpTree(sb, lvl.transform, lvl.transform, 0, pathFrag);
            string file = OutFile($"leveldump-{lvl.name}.txt");
            System.IO.File.WriteAllText(file, sb.ToString());
            return $"{lvl.name} -> {file}";
        }

        internal static void DumpTree(StringBuilder sb, Transform t, Transform root, int depth, string pathFrag)
        {
            string path = Path(t, root);
            bool show = string.IsNullOrEmpty(pathFrag) || Has(path, pathFrag);
            if (show)
            {
                sb.Append(' ', depth * 2).Append(t.gameObject.activeSelf ? "+ " : "- ").Append(t.name).Append("  {").Append(LayerMask.LayerToName(t.gameObject.layer)).Append("} [");
                foreach (var c in t.GetComponents<Component>())
                {
                    if (c == null || c is Transform) continue;
                    sb.Append(c.GetType().Name);
                    if (c is Behaviour b && !b.enabled) sb.Append("(off)");
                    if (c is Collider col && col.isTrigger) sb.Append("(trigger)");
                    sb.Append(' ');
                }
                sb.Append("]\n");
                foreach (var c in t.GetComponents<Component>())
                {
                    if (c == null || c is Transform) continue;
                    DescribeComponent(sb, c, depth);
                }
            }
            for (int i = 0; i < t.childCount; i++) DumpTree(sb, t.GetChild(i), root, depth + 1, pathFrag);
        }

        /// <summary>Interesting scalar settings plus every persistent UnityEvent call of a component.</summary>
        internal static void DescribeComponent(StringBuilder sb, Component c, int depth)
        {
            try
            {
                var settings = new StringBuilder();
                for (var type = c.GetType(); type != null && type.Assembly == typeof(M_Level).Assembly; type = type.BaseType)
                    foreach (var f in type.GetFields(Inst | BindingFlags.DeclaredOnly))
                    {
                        if (f.IsNotSerialized || (!f.IsPublic && f.GetCustomAttribute<SerializeField>() == null)) continue;
                        object v;
                        try { v = f.GetValue(c); } catch { continue; }
                        if (v is UnityEventBase ev)
                        {
                            for (int i = 0; i < ev.GetPersistentEventCount(); i++)
                                sb.Append(' ', depth * 2 + 4).Append($"{c.GetType().Name}.{f.Name}[{i}] -> {Call(ev, i)}\n");
                        }
                        else if (v is System.Collections.IList slist && slist.Count > 0 && slist[0] is string)
                        {
                            var parts = new List<string>();
                            foreach (var o in slist) if (o is string so) parts.Add(so);
                            settings.Append(f.Name).Append("=[").Append(string.Join(",", parts)).Append("] ");
                        }
                        else if (v is System.Collections.IList list && !(v is string))
                        {
                            int n = 0;
                            foreach (var o in list)
                            {
                                if (o == null) continue;
                                foreach (var nf in o.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public))
                                {
                                    object nv; try { nv = nf.GetValue(o); } catch { continue; }
                                    if (nv is UnityEventBase nev)
                                        for (int i = 0; i < nev.GetPersistentEventCount(); i++)
                                            sb.Append(' ', depth * 2 + 4).Append($"{c.GetType().Name}.{f.Name}[{n}].{nf.Name}[{i}] -> {Call(nev, i)}\n");
                                    else if (nv is string ns && !string.IsNullOrEmpty(ns) && nf.Name.IndexOf("name", StringComparison.OrdinalIgnoreCase) >= 0)
                                        sb.Append(' ', depth * 2 + 4).Append($"{c.GetType().Name}.{f.Name}[{n}].{nf.Name} = {ns}\n");
                                }
                                if (o.GetType().Assembly == typeof(M_Level).Assembly && !(o is UnityEngine.Object))
                                {
                                    // serializable game classes (attack definitions, hitbox events...): their scalar settings
                                    var el = new StringBuilder();
                                    foreach (var nf in o.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public))
                                    {
                                        object nv; try { nv = nf.GetValue(o); } catch { continue; }
                                        if (nv is bool || nv is float || nv is int || nv is Enum || (nv is string es && es.Length > 0))
                                            el.Append(nf.Name).Append('=').Append(nv is float nfl ? nfl.ToString("0.###") : nv.ToString()).Append(' ');
                                        else if (nv is UnityEngine.Object uo && uo != null)
                                            el.Append(nf.Name).Append("->").Append(uo.name).Append(' ');
                                    }
                                    if (el.Length > 0) sb.Append(' ', depth * 2 + 4).Append($"{c.GetType().Name}.{f.Name}[{n}]: {(el.Length > 1500 ? el.ToString(0, 1500) : el.ToString())}\n");
                                }
                                if (++n > 50) break;
                            }
                        }
                        else if (v is bool || v is float || v is int || v is string || v is Enum)
                        {
                            if (v is string s && s.Length == 0) continue;
                            settings.Append(f.Name).Append('=').Append(v is float fl ? fl.ToString("0.###") : v.ToString()).Append(' ');
                        }
                        else if (v != null && !(v is UnityEngine.Object) && v.GetType().IsClass && v.GetType().Assembly == typeof(M_Level).Assembly)
                            DescribePlain(sb, $"{c.GetType().Name}.{f.Name}", v, depth, 0);
                    }
                if (settings.Length > 0 && settings.Length < 2500) sb.Append(' ', depth * 2 + 4).Append($"{c.GetType().Name}: {settings}\n");
            }
            catch (Exception e) { sb.Append(' ', depth * 2 + 4).Append($"ERR {c.GetType().Name}: {e.Message}\n"); }
        }

        /// <summary>Serialized plain game objects (attack / movement modules, nested settings): scalars, object refs, lists.</summary>
        private static void DescribePlain(StringBuilder sb, string label, object o, int depth, int level)
        {
            if (o == null || level > 2) return;
            var el = new StringBuilder();
            var nested = new List<(string, object)>();
            for (var type = o.GetType(); type != null && type.Assembly == typeof(M_Level).Assembly; type = type.BaseType)
                foreach (var nf in type.GetFields(Inst | BindingFlags.DeclaredOnly))
                {
                    if (nf.IsNotSerialized || (!nf.IsPublic && nf.GetCustomAttribute<SerializeField>() == null)) continue;
                    object nv; try { nv = nf.GetValue(o); } catch { continue; }
                    if (nv is bool || nv is float || nv is int || nv is Enum || (nv is string es && es.Length > 0))
                        el.Append(nf.Name).Append('=').Append(nv is float nfl ? nfl.ToString("0.###") : nv.ToString()).Append(' ');
                    else if (nv is UnityEngine.Object uo) { if (uo != null) el.Append(nf.Name).Append("->").Append(uo.name).Append(' '); }
                    else if (nv is UnityEventBase ev)
                        for (int i = 0; i < ev.GetPersistentEventCount(); i++)
                            sb.Append(' ', depth * 2 + 4).Append($"{label}.{nf.Name}[{i}] -> {Call(ev, i)}\n");
                    else if (nv is System.Collections.IList list)
                    {
                        int n = 0;
                        foreach (var item in list)
                        {
                            if (item is string s) el.Append(nf.Name).Append('[').Append(n).Append("]=").Append(s).Append(' ');
                            else if (item != null && item.GetType().IsClass && !(item is UnityEngine.Object)) nested.Add(($"{label}.{nf.Name}[{n}]", item));
                            if (++n > 20) break;
                        }
                    }
                    else if (nv != null && nv.GetType().IsClass && nv.GetType().Assembly == typeof(M_Level).Assembly) nested.Add(($"{label}.{nf.Name}", nv));
                }
            sb.Append(' ', depth * 2 + 4).Append($"{label} ({o.GetType().Name}): {(el.Length > 2500 ? el.ToString(0, 2500) : el.ToString())}\n");
            foreach (var (l, v) in nested) DescribePlain(sb, l, v, depth, level + 1);
        }

        private static FieldInfo _fCalls, _fList, _fArgs, _fString, _fObj, _fFloat, _fInt, _fBool, _fMode;

        private static object PersistentCall(UnityEventBase ev, int i)
        {
            if (_fCalls == null) _fCalls = AccessTools.Field(typeof(UnityEventBase), "m_PersistentCalls");
            var group = _fCalls?.GetValue(ev);
            if (group == null) return null;
            if (_fList == null) _fList = AccessTools.Field(group.GetType(), "m_Calls");
            return (_fList?.GetValue(group) as System.Collections.IList)?[i];
        }

        internal static string StringArg(UnityEventBase ev, int i)
        {
            try
            {
                var call = PersistentCall(ev, i);
                if (call == null) return null;
                if (_fArgs == null) _fArgs = AccessTools.Field(call.GetType(), "m_Arguments");
                var args = _fArgs?.GetValue(call);
                if (args == null) return null;
                if (_fString == null) _fString = AccessTools.Field(args.GetType(), "m_StringArgument");
                return _fString?.GetValue(args) as string;
            }
            catch { return null; }
        }

        /// <summary>"Target(Type).Method(arg)" for a persistent call.</summary>
        internal static string Call(UnityEventBase ev, int i)
        {
            var target = ev.GetPersistentTarget(i);
            string m = ev.GetPersistentMethodName(i);
            string arg = "";
            try
            {
                var call = PersistentCall(ev, i);
                if (call != null)
                {
                    if (_fMode == null) _fMode = AccessTools.Field(call.GetType(), "m_Mode");
                    if (_fArgs == null) _fArgs = AccessTools.Field(call.GetType(), "m_Arguments");
                    var args = _fArgs?.GetValue(call);
                    int mode = Convert.ToInt32(_fMode?.GetValue(call) ?? 0);
                    if (args != null)
                    {
                        if (_fObj == null) { var at = args.GetType(); _fObj = AccessTools.Field(at, "m_ObjectArgument"); _fFloat = AccessTools.Field(at, "m_FloatArgument"); _fInt = AccessTools.Field(at, "m_IntArgument"); _fBool = AccessTools.Field(at, "m_BoolArgument"); _fString = AccessTools.Field(at, "m_StringArgument"); }
                        switch (mode)   // PersistentListenerMode: 0 EventDefined, 1 Void, 2 Object, 3 Int, 4 Float, 5 String, 6 Bool
                        {
                            case 2: var o = _fObj?.GetValue(args) as UnityEngine.Object; arg = o != null ? o.name : "null"; break;
                            case 3: arg = _fInt?.GetValue(args)?.ToString(); break;
                            case 4: arg = Convert.ToSingle(_fFloat?.GetValue(args) ?? 0f).ToString("0.###"); break;
                            case 5: arg = "\"" + _fString?.GetValue(args) + "\""; break;
                            case 6: arg = _fBool?.GetValue(args)?.ToString(); break;
                            case 0: arg = "<dyn>"; break;
                        }
                    }
                }
            }
            catch { }
            string tn = target == null ? "null" : target is Component tc ? $"{tc.name}({tc.GetType().Name})" : $"{target.name}({target.GetType().Name})";
            return $"{tn}.{m}({arg})";
        }

        internal static bool Has(string s, string frag) => !string.IsNullOrEmpty(s) && s.IndexOf(frag, StringComparison.OrdinalIgnoreCase) >= 0;

        internal static string Path(Transform t, Transform root)
        {
            var parts = new List<string>();
            for (var x = t; x != null && x != root; x = x.parent) parts.Add(x.name);
            parts.Reverse();
            return parts.Count == 0 ? "." : string.Join("/", parts);
        }
    }
}
