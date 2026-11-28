using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace ClimbTogether.UI.Lobby
{
    /// <summary>Developer helpers for the gamemode lobby (dev actions in DevModule: gm*, trinketscan, uidump).</summary>
    internal static class LobbyDev
    {
        private static string LogDir
        {
            get
            {
                string dir = Path.Combine(BepInEx.Paths.BepInExRootPath, "ct-logs");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        /// <summary>Every M_Gamemode in the asset databases.</summary>
        internal static IEnumerable<M_Gamemode> AllGamemodes()
        {
            var dbs = AccessTools.Field(typeof(CL_AssetManager), "databases")?.GetValue(null) as IEnumerable;
            if (dbs == null) yield break;
            foreach (var holder in dbs)
            {
                var db = AccessTools.Field(holder.GetType(), "database")?.GetValue(holder);
                var list = db == null ? null : AccessTools.Field(db.GetType(), "gamemodeAssets")?.GetValue(db) as IEnumerable;
                if (list == null) continue;
                foreach (var o in list) if (o is M_Gamemode gm && gm != null) yield return gm;
            }
        }

        internal static IEnumerable<Trinket> AllTrinkets()
        {
            var dbs = AccessTools.Field(typeof(CL_AssetManager), "databases")?.GetValue(null) as IEnumerable;
            if (dbs == null) yield break;
            foreach (var holder in dbs)
            {
                var db = AccessTools.Field(holder.GetType(), "database")?.GetValue(holder);
                var list = db == null ? null : AccessTools.Field(db.GetType(), "trinketAssets")?.GetValue(db) as IEnumerable;
                if (list == null) continue;
                foreach (var o in list) if (o is Trinket t && t != null) yield return t;
            }
        }

        internal static M_Gamemode FindGamemode(string name)
        {
            if (string.IsNullOrEmpty(name)) name = "GM_Campaign";
            foreach (var gm in AllGamemodes())
                if (gm.name == name || gm.gamemodeName == name) return gm;
            foreach (var gm in AllGamemodes())
                if (gm.name.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0 || (gm.gamemodeName ?? "").IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0) return gm;
            return null;
        }

        /// <summary>Opens the vanilla gamemode screen for a mode, then its new-game setup sub-panel (as the user would).</summary>
        internal static void OpenSetup(string name)
        {
            var gm = FindGamemode(name);
            var screen = UI_GamemodeScreen.instance;
            if (gm == null || screen == null) { CtLog.Warn($"[Lobby] dev: cannot open '{name}' (mode {(gm != null)}, screen {(screen != null)})"); return; }
            GmScreen.EnsureMenuPageOpen(); // like clicking the main menu's Play first (else nothing on the page is clickable)
            screen.Initialize(gm);
            var panel = GmScreen.CurrentPanel();
            if (panel != null && gm.useGamemodeSettings) panel.StartNewGame();
            CtLog.Info($"[Lobby] dev: opened setup for {gm.name}");
        }

        internal static void Dump()
        {
            var sb = new StringBuilder();
            var screen = UI_GamemodeScreen.instance;
            if (screen == null) { CtLog.Warn("[Lobby] dev: no gamemode screen"); return; }
            var canvas = screen.GetComponentInParent<Canvas>(true);
            if (canvas != null)
            {
                var scaler = canvas.GetComponent<CanvasScaler>();
                sb.AppendLine($"canvas {canvas.name} mode={canvas.renderMode} scale={canvas.scaleFactor} scaler={(scaler != null ? $"{scaler.uiScaleMode} ref={scaler.referenceResolution} match={scaler.matchWidthOrHeight}" : "none")} screen={Screen.width}x{Screen.height}");
            }
            DumpRec(screen.transform, 0, sb);
            File.WriteAllText(Path.Combine(LogDir, "gmscreen.txt"), sb.ToString());
            CtLog.Info("[Lobby] dev: hierarchy -> gmscreen.txt");
        }

        private static void DumpRec(Transform t, int depth, StringBuilder sb)
        {
            sb.Append(' ', depth * 2).Append(t.gameObject.activeSelf ? "+ " : "- ").Append(t.name);
            if (t is RectTransform rt)
                sb.Append($" [a {rt.anchorMin}-{rt.anchorMax} p {rt.pivot} pos {rt.anchoredPosition} size {rt.rect.width:0}x{rt.rect.height:0}]");
            foreach (var c in t.GetComponents<Component>())
            {
                if (c == null || c is Transform) continue;
                sb.Append(' ').Append(c.GetType().Name);
                if (c is TMPro.TMP_Text tmp) sb.Append($"(\"{Short(tmp.text)}\" font={tmp.font?.name} size={tmp.fontSize} auto={tmp.enableAutoSizing} col={tmp.color} align={tmp.alignment} style={tmp.fontStyle})");
                else if (c is Image img) sb.Append($"(sprite={img.sprite?.name} col={img.color} type={img.type})");
                else if (c is LayoutGroup lg) sb.Append($"(pad={lg.padding} align={lg.childAlignment})");
                else if (c is Button b) sb.Append($"(interactable={b.interactable} listeners={b.onClick.GetPersistentEventCount()}:{PersistentTargets(b.onClick)})");
                else if (c is Toggle tg) sb.Append($"(on={tg.isOn} interactable={tg.interactable})");
            }
            sb.AppendLine();
            foreach (Transform ch in t) DumpRec(ch, depth + 1, sb);
        }

        private static string PersistentTargets(UnityEngine.Events.UnityEventBase e)
        {
            var parts = new List<string>();
            for (int i = 0; i < e.GetPersistentEventCount(); i++) parts.Add($"{e.GetPersistentTarget(i)?.GetType().Name}.{e.GetPersistentMethodName(i)}");
            return string.Join(",", parts);
        }

        private static string Short(string s) => s == null ? "" : (s.Length > 40 ? s.Substring(0, 40) + "…" : s).Replace("\n", "\\n");

        internal static void TrinketScan()
        {
            var sb = new StringBuilder();
            foreach (var gm in AllGamemodes())
            {
                if (gm.availableTrinkets == null) continue;
                sb.AppendLine($"mode {gm.name} ({gm.gamemodeName}) settings=[{string.Join(",", (gm.gamemodeSettings ?? new List<GamemodeSetting>()).Where(s => s != null).Select(s => s.id))}] trinkets=[{string.Join(",", gm.availableTrinkets.trinkets.Select(t => t?.name))}] bindings=[{string.Join(",", gm.availableTrinkets.bindings.Select(t => t?.name))}]");
            }
            sb.AppendLine();
            foreach (var t in AllTrinkets())
            {
                var rule = LoadoutRules.Classify(t);
                sb.AppendLine($"{(t.isBinding ? "BINDING" : "TRINKET")} {t.name} \"{t.title}\" cost={t.cost} mult={t.scoreMultiplierBonus} pouches={t.pouchesToGrant} order={t.activateOrder} blacklist=[{string.Join(",", t.settingBlacklist ?? new List<string>())}] unlocked={t.IsUnlocked()} -> {(rule.HostOnly ? "HOST-ONLY" : "per-player")} ({rule.Reason})");
                sb.AppendLine($"    desc: {Short(t.description?.Replace("\n", " "))}");
                if (t.itemsToGrant != null) foreach (var i in t.itemsToGrant) sb.AppendLine($"    item {i?.name}");
                if (t.perksToGrant != null)
                    foreach (var p in t.perksToGrant)
                    {
                        if (p == null) continue;
                        sb.AppendLine($"    perk {p.name} {Fields(p, 2)}");
                        if (p.modules != null)
                            foreach (var m in p.modules) sb.AppendLine($"      module {m?.GetType().Name} {Fields(m, 1)}");
                    }
            }
            File.WriteAllText(Path.Combine(LogDir, "trinketscan.txt"), sb.ToString());
            CtLog.Info("[Lobby] dev: trinkets -> trinketscan.txt");
        }

        private static string Fields(object o, int depth)
        {
            if (o == null) return "";
            var sb = new StringBuilder();
            for (var ty = o.GetType(); ty != null && ty != typeof(object) && ty != typeof(ScriptableObject) && ty != typeof(UnityEngine.Object); ty = ty.BaseType)
                foreach (var f in ty.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (f.Name == "modules" || f.Name.StartsWith("<")) continue;
                    object v; try { v = f.GetValue(o); } catch { continue; }
                    string s = Value(v, depth);
                    if (string.IsNullOrEmpty(s) || s == "0" || s == "False" || s == "[]") continue;
                    sb.Append(f.Name).Append('=').Append(s).Append(' ');
                }
            return sb.ToString();
        }

        private static string Value(object v, int depth)
        {
            switch (v)
            {
                case null: return "";
                case string s: return "\"" + Short(s) + "\"";
                case UnityEngine.Object uo: return uo == null ? "" : uo.name;
                case IList list:
                    var items = new List<string>();
                    foreach (var x in list) { items.Add(Value(x, depth)); if (items.Count > 12) { items.Add("…"); break; } }
                    return "[" + string.Join(",", items) + "]";
            }
            var t = v.GetType();
            if (t.IsPrimitive || t.IsEnum) return Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture);
            if (depth > 0 && (t.IsSerializable || t.IsValueType)) return "{" + Fields(v, depth - 1).Trim() + "}";
            return t.Name;
        }
    }
}
