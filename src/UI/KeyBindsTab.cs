using System.Collections.Generic;
using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ClimbTogether.UI
{
    internal static class KeyBindsTab
    {
        private sealed class Row
        {
            public KeyAction Action;
            public Button[] Slots;
            public TMP_Text Note;
        }

        private static readonly List<Row> _rows = new List<Row>();
        private static Button _reset;
        private static bool _visible;

        internal static void Build(Transform page, Transform bar)
        {
            _rows.Clear();
            var list = GameUi.Box(page, true, 2f, "Binds");
            GameUi.Stretch(list);
            string group = null;
            foreach (var a in KeyBinds.Actions)
            {
                if (a.Group != group)
                {
                    group = a.Group;
                    var h = GameUi.Header(list, Title(group));
                    GameUi.Size(h, -1f, 34f);
                }
                _rows.Add(BuildRow(list, a));
            }
            if (bar != null)
            {
                _reset = GameUi.Button(bar, true, "Reset Defaults", 200f, 50f, () => KeyBinds.ResetAll());
                _reset.transform.SetAsLastSibling();
            }
        }

        private static string Title(string group) =>
            string.IsNullOrEmpty(group) ? "" : group.Substring(0, 1) + group.Substring(1).ToLowerInvariant();

        private static Row BuildRow(Transform parent, KeyAction a)
        {
            var r = new Row { Action = a, Slots = new Button[a.SlotCount] };
            var box = GameUi.Box(parent, false, 10f, "Bind");
            GameUi.Size(box, -1f, 34f);
            var label = GameUi.Text(box, a.Label, 19f, GameUi.White);
            GameUi.Size(label, 250f, 34f);
            for (int i = 0; i < a.SlotCount; i++)
            {
                int slot = i;
                var b = GameUi.Button(box, false, "", 150f, 32f, () => KeyBinds.StartCapture(a, slot));
                var rc = b.gameObject.AddComponent<RightClickHandler>();
                rc.OnRightClick = () => { if (!KeyBinds.Capturing && (a.CanUnbind || a.SlotCount > 1)) KeyBinds.Set(a, slot, KeyCode.None); };
                r.Slots[i] = b;
            }
            r.Note = GameUi.Text(box, "", 16f, GameUi.Accent);
            GameUi.Size(r.Note, -1f, 34f);
            return r;
        }

        internal static void SetVisible(bool on)
        {
            _visible = on;
            GameUi.Show(_reset, on);
        }

        internal static void Refresh()
        {
            var kit = GameUi.Kit;
            bool capturing = KeyBinds.Capturing;
            if (kit?.Overlay != null)
            {
                if (kit.Overlay.activeSelf != capturing) kit.Overlay.SetActive(capturing);
                if (capturing)
                {
                    string msg = KeyBinds.LastMessage ?? "";
                    string sub = msg.Contains("refused") ? UiStyle.Sanitize(msg, 120) : "Esc to cancel";
                    GameUi.Set(kit.OverlayText, $"PRESS A KEY\n<size=45%><color=#BBBBBB>{KeyBinds.CaptureAction?.Label} - {sub}</color></size>");
                }
            }
            if (!_visible) return;
            if (_reset != null) _reset.interactable = !capturing;
            var snapshot = KeyBinds.Snapshot();
            foreach (var r in _rows)
            {
                var a = r.Action;
                var sb = new StringBuilder();
                for (int i = 0; i < r.Slots.Length; i++)
                {
                    var key = a.Get(i);
                    var b = r.Slots[i];
                    GameUi.SetLabel(b, key == KeyCode.None ? "-" : KeyBinds.Name(key));
                    b.interactable = !capturing;
                    GameUi.Select(b, capturing && KeyBinds.CaptureAction == a && KeyBinds.CaptureSlot == i, false);
                    if (key == KeyCode.None) continue;
                    foreach (var id in Networking.KeyBindModel.ConflictingActions(snapshot, a.Id, (int)key, KeyBinds.MayShare))
                        Append(sb, KeyBinds.Name(key) + " also " + (KeyBinds.Find(id)?.Label ?? id));
                    string game = KeyBinds.GameConflict(a, key);
                    if (game.Length > 0) Append(sb, KeyBinds.Name(key) + " also " + game);
                }
                GameUi.Set(r.Note, sb.ToString());
            }
        }

        private static void Append(StringBuilder sb, string s)
        {
            if (sb.Length > 0) sb.Append(", ");
            sb.Append(s);
        }
    }
}
