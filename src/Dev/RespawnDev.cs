using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using ClimbTogether.Game.Players;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Dev
{
    internal static class RespawnDev
    {
        public static string Run(string[] parts, ENT_Player p)
        {
            switch (parts[0])
            {
                case "terminalscan": return TerminalScan();
                case "terminals": return Live(p);
                case "respawnall": return RespawnComputer.Request(RespawnButtonMath.AllTargets);
                case "usecomputerany": return UseNearestComputer(p, anyKind: true, id: parts.Length > 1 ? parts[1] : null);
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
                case "respawntitle": return ClickTitleButton();
            }
            return null;
        }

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
                    bool old = lvl != null && lvl.safeArea;
                    bool nw = RespawnTerminals.ShowsButtonPrefab(pc, lvl, ch, out string why);
                    if (old) before++;
                    if (nw) now++;
                    string files = DesktopFiles(pc, out string auto);
                    rows.Add($"{kv.Key} | {(ch != null ? "chamber" : "level")} | safe={(lvl != null && lvl.safeArea)} | region={(lvl?.region != null ? lvl.region.name : "-")} "
                           + $"| {DevArgs.PathPlain(pc.transform, root.transform)} | id='{pc.computerID}' | desktop={(pc.desktopData != null ? pc.desktopData.name : "-")} "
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

    

        internal static string ListRespawn()
        {
            var me = ENT_Player.playerObject;
            var pc = me != null ? RespawnComputer.NearestComputer(me.transform.position, 30f) : null;
            return $"enabled={RespawnComputer.Enabled} cost={RespawnComputer.Cost} pool={CL_GameManager.runRoaches} dead=[{string.Join(",", RespawnComputer.DeadTeammates().Select(p => p.ToString()))}] "
                 + $"nearest computer={(pc != null ? $"'{pc.computerID}' {Vector3.Distance(pc.transform.position, me.transform.position):0.0} m terminal={RespawnTerminals.ShowsButton(pc)} breakroom={RespawnComputer.IsBreakroomComputer(pc)} level={LevelSpace.LevelOf(pc.transform)}" : "none")} "
                 + $"active={(OS_Manager.activeComputer != null)}";
        }

        internal static string UseNearestComputer(ENT_Player p, bool anyKind = false, string id = null)
        {
            if (p == null) return "no player";
            OS_Computer_Interface best = null; float bd = float.MaxValue;
            foreach (var pc in UnityEngine.Object.FindObjectsByType<OS_Computer_Interface>(FindObjectsSortMode.None))
            {
                if (pc == null || !pc.isActiveAndEnabled || !(anyKind ? RespawnTerminals.ShowsButton(pc) : RespawnComputer.IsBreakroomComputer(pc))) continue;
                if (id != null && (pc.computerID == null || pc.computerID.IndexOf(id, StringComparison.OrdinalIgnoreCase) < 0)) continue;
                float d = (pc.transform.position - p.transform.position).sqrMagnitude;
                if (d < bd) { bd = d; best = pc; }
            }
            if (best == null) return anyKind ? "no terminal loaded" : "no break-room computer loaded";
            var stand = best.playerPosition != null ? best.playerPosition.position : best.transform.position + best.transform.forward;
            p.Teleport(stand + Vector3.up * 0.1f);
            Plugin.Instance.StartCoroutine(ActivateLater(best));
            return $"teleported to computer '{best.computerID}' (level {LevelSpace.LevelOf(best.transform)} {RespawnComputer.LevelName(best)}), activating";
        }

        private static IEnumerator ActivateLater(OS_Computer_Interface pc)
        {
            yield return new WaitForSecondsRealtime(1f);
            try { pc.ActivateComputer(); CtLog.Info("[Respawn] dev: computer activated: " + (OS_Manager.activeComputer != null)); }
            catch (Exception e) { CtLog.Warn("[Respawn] dev: activate: " + e.Message); }
        }

        internal static string OpenApp(string button = null)
        {
            var os = OS_Manager.activeComputer;
            if (os == null) return "no active computer";
            if (button != null)
            {
                var msg = os.messageManager != null ? os.messageManager.GetComponentsInChildren<Message>(false).LastOrDefault() : null;
                if (msg == null) return "no message open";
                string text = msg.textObject != null ? msg.textObject.text : "";
                if (button == "a") msg.OptionA(""); else msg.CloseMessage("");
                return $"pressed {(button == "a" ? "option A" : "close")} on: {text.Replace("\n", " | ")}";
            }
            var fs = os.GetFilesystem();
            var file = fs?.desktop?.subFiles?.FirstOrDefault(f => f != null && f.data == RespawnComputer.FileTag);
            if (file == null || file.fileObject == null)
                return "no RESPAWN icon; desktop: " + string.Join(", ", fs?.desktop?.subFiles?.Where(f => f != null).Select(f => $"{f.name}@{f.position}") ?? new string[0]);
            file.fileObject.OpenFile();
            var shown = os.messageManager != null ? os.messageManager.GetComponentsInChildren<Message>(false).LastOrDefault() : null;
            return "opened RESPAWN; message: " + (shown != null && shown.textObject != null ? shown.textObject.text.Replace("\n", " | ") : "(none yet)")
                 + "; icons: " + string.Join(", ", fs.desktop.subFiles.Where(f => f != null).Select(f => $"{f.name}@{f.position}"));
        }

        public static string TeleportToRespawnSpot(ENT_Player player, string frag)
        {
            foreach (var kv in LevelSpace.Levels)
            {
                var ml = kv.Value != null ? kv.Value.GetComponent<M_Level>() : null;
                if (ml == null || ml.name.IndexOf(frag, System.StringComparison.OrdinalIgnoreCase) < 0) continue;
                var spot = Breakrooms.SpawnPoint(ml, out _);
                player.Teleport(spot);
                return $"teleported to the respawn spot of level {kv.Key} {ml.name} (safeArea {ml.safeArea}) at {spot}";
            }
            return $"no loaded level matching '{frag}'";
        }

        internal static string ClickTitleButton()
        {
            var os = OS_Manager.activeComputer;
            if (os == null) return "no active computer";
            var b = os.GetComponentsInChildren<UnityEngine.UI.Button>(true).FirstOrDefault(x => x != null && x.name == RespawnTerminals.TitleButtonName);
            if (b == null) return "no title bar Respawn button";
            b.onClick.Invoke();
            var msg = os.messageManager != null ? os.messageManager.GetComponentsInChildren<Message>(false).LastOrDefault() : null;
            return "clicked; message: " + (msg != null && msg.textObject != null ? msg.textObject.text.Replace("\n", " | ") : "(none)");
        }

        internal static string Live(ENT_Player me)
        {
            var sb = new StringBuilder();
            var pos = me != null ? me.transform.position : Vector3.zero;
            var all = UnityEngine.Object.FindObjectsByType<OS_Computer_Interface>(FindObjectsInactive.Include, FindObjectsSortMode.None)
                .Where(pc => pc != null).OrderBy(pc => (pc.transform.position - pos).sqrMagnitude).ToList();
            sb.Append(all.Count).Append(" computers");
            foreach (var pc in all.Take(12))
            {
                ushort lvl = LevelSpace.LevelOf(pc.transform);
                var ml = pc.GetComponentInParent<M_Level>(true);
                var os = pc.GetComputer();
                var fs = os != null ? os.GetFilesystem() : null;
                bool built = fs != null && fs.desktop != null && fs.desktop.file != null;
                sb.Append($" | '{pc.computerID}' {Vector3.Distance(pc.transform.position, pos):0} m level {lvl} {(ml != null ? ml.name : "-")} safe={(ml != null && ml.safeArea)} "
                        + $"active={pc.isActiveAndEnabled} terminal={RespawnTerminals.ShowsButton(pc)} desktop={(built ? "built" : "not built")} icon={(built ? RespawnTerminals.HasIcon(fs).ToString() : "-")} titleButton={RespawnTerminals.HasTitleButton(os)}");
            }
            return sb.ToString();
        }
    }
}
