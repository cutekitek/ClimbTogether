using System.Globalization;
using System.Text;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.UI
{
    /// <summary>
    /// Dev actions for the KEY BINDINGS tab (from DevModule's default branch; work in <c>-ct-menu-do</c> and <c>-ct-do</c>):
    /// <c>keystab [keys|session]</c> (open the multiplayer window on that tab), <c>menuclose</c>, <c>binds</c> (every action,
    /// its keys, conflicts), <c>bindcapture ACTION [SLOT]</c> (click that slot), <c>presskey KEY [HOLD_S]</c> (simulate a key /
    /// mouse button press: quiet instances have no keyboard; reaches the capture and every mod hotkey), <c>bindset ACTION SLOT
    /// KEY</c>, <c>bindclear ACTION SLOT</c>, <c>bindreset ACTION|all</c>. The game's pause menu: the existing <c>pause</c>.
    /// </summary>
    internal static class KeyBindsDev
    {
        public static string Run(string[] parts)
        {
            if (parts == null || parts.Length == 0) return null;
            string a1 = parts.Length > 1 ? parts[1] : "";
            int slot = parts.Length > 2 && int.TryParse(parts[2], out int s) ? s : 0;
            switch (parts[0])
            {
                case "keystab":
                    MultiplayerMenu.Open();
                    return MultiplayerMenu.SelectTab(a1.Length > 0 ? a1 : "keys") ? "menu open on tab " + MultiplayerMenu.CurrentTab : "no tab " + a1;
                case "menuclose":
                    MultiplayerMenu.Close();
                    return "menu closed";
                case "binds": return List();
                case "bindcapture":
                {
                    var a = KeyBinds.Find(a1);
                    if (a == null) return "no action " + a1;
                    if (!MultiplayerMenu.IsOpen) MultiplayerMenu.Open();
                    MultiplayerMenu.SelectTab("keys");
                    KeyBinds.StartCapture(a, parts.Length > 2 ? slot : 0);
                    return $"capturing {a.Label} slot {(parts.Length > 2 ? slot : 0)}";
                }
                case "presskey":
                {
                    if (!KeyBinds.TryParse(a1, out var k) || k == KeyCode.None) return "no key " + a1;
                    float hold = parts.Length > 2 && float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float h) ? h : 0.1f;
                    KeyBinds.Simulate(k, hold);
                    return $"simulated {k} (held {hold:0.##} s) next frame; capturing={KeyBinds.Capturing}";
                }
                case "bindset":
                {
                    var a = KeyBinds.Find(a1);
                    if (a == null) return "no action " + a1;
                    if (parts.Length < 4 || !KeyBinds.TryParse(parts[3], out var k)) return "usage: bindset ACTION SLOT KEY";
                    return KeyBinds.Set(a, slot, k);
                }
                case "bindclear":
                {
                    var a = KeyBinds.Find(a1);
                    return a == null ? "no action " + a1 : KeyBinds.Set(a, slot, KeyCode.None);
                }
                case "bindreset":
                    if (a1 == "all") return KeyBinds.ResetAll();
                    return KeyBinds.ResetAction(KeyBinds.Find(a1));
                default: return null;
            }
        }

        private static string List()
        {
            var sb = new StringBuilder();
            foreach (var a in KeyBinds.Actions)
            {
                sb.Append($"\n  {a.Id} '{a.Label}': {KeyBinds.Keys(a)}{(KeyBinds.IsDefault(a) ? "" : " (changed)")}");
                for (int i = 0; i < a.SlotCount; i++)
                {
                    var e = a.Entries[i]?.Invoke();
                    sb.Append(i == 0 ? " [" : ", ").Append(e != null ? e.Definition.Section + "." + e.Definition.Key + "=" + e.Value : "unbound config");
                }
                sb.Append(']');
            }
            var conflicts = KeyBindModel.Conflicts(KeyBinds.Snapshot(), KeyBinds.MayShare);
            sb.Append($"\n  conflicts: {conflicts.Count}");
            foreach (var c in conflicts) sb.Append($" {c.A.Action}/{c.B.Action}={KeyBinds.Name((KeyCode)c.A.Key)};");
            return "key bindings:" + sb;
        }
    }
}
