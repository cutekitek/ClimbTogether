using System;
using System.Collections;
using System.Reflection;
using System.Text;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Dev
{
    /// <summary>Dev actions for scripted world effects (Deadman's Handle nuke etc.): <c>firezone</c>, <c>fxstate</c>, <c>prefabdump</c>.</summary>
    internal static class WorldFxDev
    {
        private static readonly MethodInfo ZoneEnter = AccessTools.Method(typeof(UT_TriggerZone), "OnTriggerEnter");

        /// <summary>
        /// firezone NAME... [peer]: run the nearest active UT_TriggerZone whose name contains NAME as if that player's
        /// body entered it (the local player, or the proxy of a remote peer, exactly as physics would call it).
        /// </summary>
        public static string FireZone(ENT_Player player, string[] parts)
        {
            int last = parts.Length;
            byte peer = Net.LocalPeer;
            if (parts.Length > 2 && byte.TryParse(parts[parts.Length - 1], out var pp)) { peer = pp; last--; }
            string frag = string.Join(" ", parts, 1, last - 1);
            UT_TriggerZone best = null; float bd = float.MaxValue;
            foreach (var tz in UnityEngine.Object.FindObjectsByType<UT_TriggerZone>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (tz == null || tz.name.IndexOf(frag, StringComparison.OrdinalIgnoreCase) < 0) continue;
                float d = player != null ? (tz.transform.position - player.transform.position).sqrMagnitude : 0f;
                if (d < bd) { bd = d; best = tz; }
            }
            if (best == null) return "no active trigger zone named " + frag;
            GameObject body = null;
            if (peer == Net.LocalPeer || !Net.Active) body = player != null ? player.gameObject : null;
            else body = PlayerRegistry.Get(peer)?.TargetObject;
            if (body == null) return $"no body for peer {peer}";
            Collider col = null;
            foreach (var c in body.GetComponentsInChildren<Collider>(true))
            {
                var tg = c.GetComponent<ObjectTagger>();
                if (tg != null && tg.HasTagInList(best.entityTags)) { col = c; break; }
            }
            if (col == null) return $"peer {peer}'s body has no collider tagged [{string.Join(",", best.entityTags ?? new string[0])}]";
            ZoneEnter.Invoke(best, new object[] { col });
            var box = best.GetComponent<BoxCollider>();
            return $"zone '{best.name}' entered by peer {peer} ({col.name}); bounds {(box != null ? box.bounds.ToString() : "-")}";
        }

        public static string FxState(string frag)
        {
            var sb = new StringBuilder();
            sb.Append(Game.Interact.WorldFxSpawns.Describe());
            var live = Game.Events.EventsRuntime.LiveDict;
            sb.Append(" | live events [");
            if (live != null) foreach (var k in live.Keys) sb.Append(k).Append(' ');
            sb.Append(']');
            try
            {
                var ui = CL_UIManager.instance;
                var dict = ui != null ? AccessTools.Field(typeof(CL_UIManager), "vignetteDict")?.GetValue(ui) as IDictionary : null;
                if (dict != null)
                {
                    sb.Append(" | vignettes");
                    foreach (DictionaryEntry e in dict)
                    {
                        if (e.Value == null) continue;
                        var img = e.Value.GetType().GetField("image", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(e.Value) as UnityEngine.UI.Graphic;
                        var vals = new StringBuilder();
                        foreach (var f in e.Value.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                            if (f.FieldType == typeof(float)) vals.Append(f.Name).Append('=').Append(((float)f.GetValue(e.Value)).ToString("0.00")).Append(',');
                        string a = img != null ? img.color.a.ToString("0.00") : "?";
                        if (vals.ToString().Contains("=0.00,") && a == "0.00" && vals.ToString().IndexOf("=1", StringComparison.Ordinal) < 0) continue; // idle
                        sb.Append($" {e.Key}[a={a} {vals}]");
                    }
                }
            }
            catch (Exception ex) { sb.Append(" | vignette err " + ex.Message); }
            if (!string.IsNullOrEmpty(frag))
            {
                int n = 0;
                foreach (var t in UnityEngine.Object.FindObjectsByType<Transform>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                    if (t != null && t.parent != null && t.name.IndexOf(frag, StringComparison.OrdinalIgnoreCase) >= 0 && t.name.Contains("(Clone)")) n++;
                sb.Append($" | scene clones '{frag}' {n}");
            }
            return sb.ToString();
        }

        public static string PrefabDump(string name)
        {
            foreach (var g in Resources.FindObjectsOfTypeAll<GameObject>())
            {
                if (g == null || g.scene.IsValid() || g.transform.parent != null || !string.Equals(g.name, name, StringComparison.OrdinalIgnoreCase)) continue;
                var sb = new StringBuilder($"PREFAB {g.name}\n");
                LevelProbe.DumpTree(sb, g.transform, g.transform, 0, "");
                string file = LevelProbe.OutFile($"prefabdump-{g.name}.txt");
                System.IO.File.WriteAllText(file, sb.ToString());
                return $"{g.name} -> {file}";
            }
            return "no prefab named " + name;
        }
    }
}
