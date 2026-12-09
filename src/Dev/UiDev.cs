using System.Collections.Generic;
using System.IO;
using System.Text;
using DarkMachine.UI;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ClimbTogether.Dev
{
    internal static class UiDev
    {
        public static string Run(string[] parts)
        {
            if (parts == null || parts.Length == 0) return null;
            string a1 = parts.Length > 1 ? parts[1] : "";
            switch (parts[0])
            {
                case "uishot":
                {
                    string dir = Path.Combine(BepInEx.Paths.BepInExRootPath, "ct-logs");
                    Directory.CreateDirectory(dir);
                    string file = Path.Combine(dir, (a1.Length > 0 ? a1 : "ui") + ".png");
                    ScreenCapture.CaptureScreenshot(file);
                    return "screenshot -> " + file;
                }
                case "uisettings": return UI.Voice.VoiceSettingsPage.Open(a1.Length > 0 ? a1 : "audio");
                case "uitab": return UI.Voice.VoiceSettingsPage.SelectTab(a1);
                case "say": UI.ChatFeed.Say(string.Join(" ", parts, 1, parts.Length - 1)); return "said";
                case "chatopen": UI.ChatFeed.OpenInput(); return "chat input open";
                case "chatclose": UI.ChatFeed.CloseInput(); return "chat input closed";
                case "netstats": UI.NetOverlay.Visible = a1 != "off"; return "net stats " + UI.NetOverlay.Visible;
                case "toast": UI.Toasts.Show(string.Join(" ", parts, 1, parts.Length - 1)); return "toast shown";
                case "quit": Application.Quit(); return "quitting";
                case "uitree": return TreeDump(a1, parts.Length > 2 && int.TryParse(parts[2], out int d) ? d : 8);
                default: return null;
            }
        }

        private static string TreeDump(string what, int depth)
        {
            var sb = new StringBuilder();
            foreach (var c in Object.FindObjectsByType<Canvas>(FindObjectsSortMode.None))
            {
                if (c == null || !c.isRootCanvas || !c.gameObject.activeInHierarchy) continue;
                if (what.Length > 0 && c.name.IndexOf(what, System.StringComparison.OrdinalIgnoreCase) < 0) continue;
                sb.Append($"\nCANVAS {c.name} mode {c.renderMode} scale {c.scaleFactor} sort {c.sortingOrder}");
                var cs = c.GetComponent<CanvasScaler>();
                if (cs != null) sb.Append($" scaler {cs.uiScaleMode} ref {cs.referenceResolution} match {cs.matchWidthOrHeight}");
                Tree(sb, c.transform, 0, depth);
            }
            string dir = Path.Combine(BepInEx.Paths.BepInExRootPath, "ct-logs");
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, "uitree" + (what.Length > 0 ? "-" + what : "") + ".txt");
            File.WriteAllText(file, sb.ToString());
            return "tree -> " + file + " (" + sb.Length + " chars)";
        }

        private static void Tree(StringBuilder sb, Transform t, int depth, int max)
        {
            sb.Append('\n').Append(' ', depth * 2).Append(t.name).Append(t.gameObject.activeSelf ? "" : " (off)").Append(" [");
            bool first = true;
            foreach (var c in t.GetComponents<Component>())
            {
                if (c == null) continue;
                if (!first) sb.Append(',');
                first = false;
                sb.Append(c.GetType().Name);
            }
            sb.Append(']');
            if (t is RectTransform rt) sb.Append($" {rt.rect.width:0}x{rt.rect.height:0} @{rt.anchoredPosition.x:0},{rt.anchoredPosition.y:0} a{rt.anchorMin}-{rt.anchorMax}");
            var img = t.GetComponent<Image>();
            if (img != null) sb.Append($" img '{(img.sprite != null ? img.sprite.name : "-")}' {img.type} col {img.color} mat '{(img.material != null ? img.material.name : "-")}'");
            var raw = t.GetComponent<RawImage>();
            if (raw != null) sb.Append($" raw '{(raw.texture != null ? raw.texture.name : "-")}' col {raw.color}");
            var tx = t.GetComponent<TMP_Text>();
            if (tx != null) sb.Append($" text '{tx.text}' font '{(tx.font != null ? tx.font.name : "-")}' size {tx.fontSize} col {tx.color} style {tx.fontStyle} align {tx.alignment}");
            var sel = t.GetComponent<Selectable>();
            if (sel != null) sb.Append($" sel {sel.transition} n{sel.colors.normalColor} h{sel.colors.highlightedColor} p{sel.colors.pressedColor} s{sel.colors.selectedColor}");
            var tg = t.GetComponent<UI_TabGroup>();
            if (tg != null && tg.tabs != null) foreach (var tab in tg.tabs) if (tab != null) sb.Append($" tab:{tab.name}->{(tab.tabObject != null ? tab.tabObject.name : "-")}");
            if (depth >= max) return;
            for (int i = 0; i < t.childCount; i++) Tree(sb, t.GetChild(i), depth + 1, max);
        }

        internal static Button ButtonLabeled(IEnumerable<Button> buttons, string label)
        {
            foreach (var b in buttons)
            {
                if (b == null || !b.gameObject.activeInHierarchy) continue;
                var t = b.GetComponentInChildren<TMP_Text>(true);
                if (t != null && string.Equals((t.text ?? "").Trim(), label, System.StringComparison.OrdinalIgnoreCase)) return b;
            }
            return null;
        }
    }
}
