using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using ClimbTogether.Game.Players;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Dev
{
    /// <summary>
    /// Dev actions of the respawn-button pass (reached through <see cref="EconomyDev"/>, so DevModule is unchanged).
    /// <list type="bullet">
    /// <item><c>terminalscan</c>: every OS_Computer_Interface in every level / chamber prefab of the level database, with
    ///   its level, safeArea, region, computer id, desktop files (auto-opened apps marked) and whether it showed the
    ///   RESPAWN icon in 0.3.12 and now -> <c>ct-logs/terminalscan.txt</c>.</item>
    /// <item><c>terminals</c>: the live computers here (distance, level, terminal or not, OS initialised, icon present).</item>
    /// <item><c>respawnall</c>: press "Respawn all" at the computer in use (or the nearest one within 8 m).</item>
    /// <item><c>usecomputerany [id]</c>: teleport to the nearest live terminal of any kind (not only break rooms; with an
    ///   id: whose computerID contains it) and use it.</item>
    /// <item><c>leavecomputer</c>: leave the computer in use (DeactivateComputer).</item>
    /// <item><c>respawntitle</c>: click the title bar "Respawn" of the computer in use (its Button.onClick).</item>
    /// <item><c>osdump</c>: the computer in use: OS_Manager fields and UI hierarchy -> <c>ct-logs/osdump-ID.txt</c>.</item>
    /// <item><c>respawnrule</c>: the respawn method in force and the automatic paths it allows.</item>
    /// </list>
    /// </summary>
    internal static class RespawnDev
    {
        public static string Run(string[] parts, ENT_Player p)
        {
            switch (parts[0])
            {
                case "terminalscan": return TerminalScan();
                case "terminals": return RespawnTerminals.DevLive(p);
                case "respawnall": return RespawnComputer.Request(RespawnButtonMath.AllTargets);
                case "usecomputerany": return RespawnComputer.DevUseNearestComputer(p, anyKind: true, id: parts.Length > 1 ? parts[1] : null);
                case "leavecomputer":
                {
                    var os = OS_Manager.activeComputer;
                    if (os == null || os.worldInterface == null) return "no active computer";
                    os.worldInterface.DeactivateComputer();
                    return $"left computer '{os.worldInterface.computerID}'";
                }
                case "respawnrule":
                    return $"method {CtConfig.EffectiveRespawnMethod} automatic break-room respawn {(RespawnButtonMath.AutomaticBreakroomRespawn(CtConfig.EffectiveRespawnMethod) ? "on" : "off")}"
                         + $"; button {(RespawnComputer.Enabled ? "on" : "off")} cost {RespawnComputer.Cost}; admin ct_respawn and team disk lives always on";
                case "osdump": return OsDump();
                case "respawntitle": return RespawnTerminals.DevClickTitleButton();
            }
            return null;
        }

        /// <summary>The active computer's OS object: OS_Manager fields and the UI hierarchy (components, rects, texts).</summary>
        private static string OsDump()
        {
            var os = OS_Manager.activeComputer;
            if (os == null) return "no active computer";
            var sb = new StringBuilder();
            sb.Append($"OS of computer '{os.worldInterface?.computerID}'\nfields:\n");
            foreach (var f in HarmonyLib.AccessTools.GetDeclaredFields(typeof(OS_Manager)))
            {
                object v; try { v = f.IsStatic ? f.GetValue(null) : f.GetValue(os); } catch { v = "?"; }
                string s = v is UnityEngine.Object uo ? (uo != null ? uo.name + " (" + uo.GetType().Name + ")" : "null") : v?.ToString() ?? "null";
                sb.Append($"  {f.FieldType.Name} {f.Name} = {s}\n");
            }
            sb.Append("hierarchy:\n");
            Walk(os.transform, 0, sb);
            string dir = System.IO.Path.Combine(BepInEx.Paths.BepInExRootPath, "ct-logs");
            Directory.CreateDirectory(dir);
            string id = string.IsNullOrEmpty(os.worldInterface?.computerID) ? "noid" : os.worldInterface.computerID.Replace("~", "_");
            string file = System.IO.Path.Combine(dir, "osdump-" + id + ".txt");
            File.WriteAllText(file, sb.ToString());
            return "-> " + file;
        }

        private static void Walk(Transform t, int depth, StringBuilder sb)
        {
            sb.Append(new string(' ', depth * 2)).Append(t.gameObject.activeSelf ? "" : "(off) ").Append(t.name).Append(" [");
            sb.Append(string.Join(",", t.GetComponents<Component>().Where(c => c != null && !(c is Transform)).Select(c => c.GetType().Name)));
            sb.Append(']');
            if (t is RectTransform rt) sb.Append($" pos {rt.anchoredPosition} size {rt.sizeDelta} anchors {rt.anchorMin}-{rt.anchorMax} pivot {rt.pivot}");
            var txt = t.GetComponent<TMPro.TMP_Text>();
            if (txt != null) sb.Append(" text '").Append((txt.text ?? "").Replace("\n", "|")).Append('\'');
            var btn = t.GetComponent<UnityEngine.UI.Button>();
            if (btn != null)
            {
                int n = btn.onClick.GetPersistentEventCount();
                for (int i = 0; i < n; i++) sb.Append($" onClick {btn.onClick.GetPersistentTarget(i)?.GetType().Name}.{btn.onClick.GetPersistentMethodName(i)}");
            }
            sb.Append('\n');
            if (depth < 14) foreach (Transform c in t) Walk(c, depth + 1, sb);
        }

        private static string TerminalScan()
        {
            var levels = DoorCloserScan.CollectLevels(out string dbInfo);
            var rows = new List<string>();
            int total = 0, before = 0, now = 0;
            var byLevel = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (var kv in levels.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                var root = kv.Value;
                var ml = root.GetComponent<M_Level>();
                var ch = root.GetComponent<M_Chamber>();
                foreach (var pc in root.GetComponentsInChildren<OS_Computer_Interface>(true))
                {
                    if (pc == null) continue;
                    total++;
                    var lvl = pc.GetComponentInParent<M_Level>(true) ?? ml;
                    bool old = lvl != null && lvl.safeArea;           // 0.3.12 rule: M_Level.safeArea only
                    bool nw = RespawnTerminals.ShowsButtonPrefab(pc, lvl, ch, out string why);
                    if (old) before++;
                    if (nw) now++;
                    string files = DesktopFiles(pc, out string auto);
                    rows.Add($"{kv.Key} | {(ch != null ? "chamber" : "level")} | safe={(lvl != null && lvl.safeArea)} | region={(lvl?.region != null ? lvl.region.name : "-")} "
                           + $"| {Path(pc.transform, root.transform)} | id='{pc.computerID}' | desktop={(pc.desktopData != null ? pc.desktopData.name : "-")} "
                           + $"| auto-open=[{auto}] | 0.3.12={(old ? "yes" : "NO")} | now={(nw ? "yes" : "no")} ({why}) | files=[{files}]");
                }
            }
            var sb = new StringBuilder();
            sb.Append($"terminalscan: {levels.Count} prefabs ({dbInfo}); {total} OS_Computer_Interface; RESPAWN icon in 0.3.12: {before}; now: {now}\n");
            sb.Append("rows: prefab | kind | M_Level.safeArea | region | object path | computerID | desktop data | auto-opened files | icon 0.3.12 | icon now (why) | desktop files\n");
            foreach (var r in rows) sb.Append(r).Append('\n');
            string dir = System.IO.Path.Combine(BepInEx.Paths.BepInExRootPath, "ct-logs");
            Directory.CreateDirectory(dir);
            string file = System.IO.Path.Combine(dir, "terminalscan.txt");
            File.WriteAllText(file, sb.ToString());
            return $"{levels.Count} prefabs, {total} computers, icon before {before}, now {now} -> {file}";
        }

        private static string DesktopFiles(OS_Computer_Interface pc, out string autoOpen)
        {
            autoOpen = "";
            if (pc.desktopData == null) return "";
            OS_DiskData copy = null;
            try
            {
                copy = UnityEngine.Object.Instantiate(pc.desktopData);
                var list = copy.GetFiles();
                if (list == null) return "";
                autoOpen = string.Join(",", list.Where(f => f != null && f.openOnInitialize).Select(f => f.name + (f.windowAsset != null ? ":" + f.windowAsset.name : "")));
                return string.Join(",", list.Where(f => f != null).Select(f => f.name));
            }
            catch (Exception e) { return "error " + e.Message; }
            finally { if (copy != null) UnityEngine.Object.Destroy(copy); }
        }

        private static string Path(Transform t, Transform root)
        {
            var names = new List<string>();
            for (var x = t; x != null && x != root; x = x.parent) names.Add(x.name);
            names.Reverse();
            return string.Join("/", names);
        }
    }
}
