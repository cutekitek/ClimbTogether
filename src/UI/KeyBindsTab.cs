using UnityEngine;

namespace ClimbTogether.UI
{
    /// <summary>
    /// The KEY BINDINGS tab of the multiplayer window (<see cref="MultiplayerMenu"/>): one row per action of
    /// <see cref="KeyBinds"/> with its name, its key slots and a Default button. Click a slot, then press a key or mouse
    /// button (Esc cancels); "x" unbinds a slot; "Default" resets the row; RESET ALL resets every key. While a slot waits,
    /// every other control is disabled, so the click that is captured can't also press a button of the window.
    /// Conflicts with other mod keys and the game's own bindings are shown under the row.
    /// </summary>
    internal static class KeyBindsTab
    {
        private static Vector2 _scroll;

        internal static void Draw()
        {
            bool capturing = KeyBinds.Capturing;
            GUILayout.BeginHorizontal();
            GUILayout.Label("KEY BINDINGS", UiStyle.Header);
            GUILayout.FlexibleSpace();
            GUILayout.Label("saved to climbtogether.coop.cfg, applies at once", UiStyle.Small);
            GUILayout.EndHorizontal();
            GUILayout.Label("Click a key, then press the new key or mouse button. Esc cancels, x unbinds.", UiStyle.Small);
            GUILayout.Space(4);

            _scroll = GUILayout.BeginScrollView(_scroll, GUILayout.Height(420));
            string group = null;
            var snapshot = KeyBinds.Snapshot();
            foreach (var a in KeyBinds.Actions)
            {
                if (a.Group != group)
                {
                    group = a.Group;
                    GUILayout.Space(group == "GENERAL" ? 0 : 6);
                    UiStyle.ColorLabel(group, UiStyle.Dim, UiStyle.Small);
                }
                DrawRow(a, capturing, snapshot);
            }
            GUILayout.EndScrollView();

            GUILayout.Space(6);
            GUILayout.BeginHorizontal();
            GUI.enabled = !capturing;
            if (GUILayout.Button("RESET ALL TO DEFAULTS", UiStyle.Button, GUILayout.Width(240))) KeyBinds.ResetAll();
            GUI.enabled = true;
            GUILayout.Space(10);
            if (Time.unscaledTime - KeyBinds.LastMessageTime < 8f || capturing)
                UiStyle.ColorLabel(UiStyle.Sanitize(KeyBinds.LastMessage, 110), capturing ? UiStyle.Accent : UiStyle.Text, UiStyle.Small);
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
        }

        private static void DrawRow(KeyAction a, bool capturing, System.Collections.Generic.List<Networking.KeySlot> snapshot)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(new GUIContent(a.Label, a.Help), UiStyle.Label, GUILayout.Width(200));
            for (int i = 0; i < 3; i++)
            {
                if (i >= a.SlotCount) { GUILayout.Space(156); continue; }   // slot button + x + gaps (with button margins)
                bool mine = capturing && KeyBinds.CaptureAction == a && KeyBinds.CaptureSlot == i;
                var key = a.Get(i);
                GUI.enabled = !capturing || mine;
                string text = mine ? "> press a key <" : KeyBinds.Name(key);
                var old = UiStyle.Button.normal.textColor;
                if (mine) UiStyle.Button.normal.textColor = UiStyle.Accent;
                else if (key == KeyCode.None) UiStyle.Button.normal.textColor = UiStyle.Dim;
                bool clicked = GUILayout.Button(text, UiStyle.Button, GUILayout.Width(116));
                UiStyle.Button.normal.textColor = old;
                if (clicked)
                {
                    if (mine) KeyBinds.CancelCapture("clicked again");
                    else KeyBinds.StartCapture(a, i);
                }
                GUI.enabled = !capturing && key != KeyCode.None && (a.CanUnbind || a.SlotCount > 1);
                if (GUILayout.Button("x", UiStyle.Button, GUILayout.Width(26))) KeyBinds.Set(a, i, KeyCode.None);
                GUI.enabled = true;
                GUILayout.Space(4);
            }
            GUI.enabled = !capturing && !KeyBinds.IsDefault(a);
            if (GUILayout.Button("Default", UiStyle.Button, GUILayout.Width(84))) KeyBinds.ResetAction(a);
            GUI.enabled = true;
            GUILayout.EndHorizontal();

            // warnings: other mod actions with the same key, the game's own bindings
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < a.SlotCount; i++)
            {
                var key = a.Get(i);
                if (key == KeyCode.None) continue;
                var mod = Networking.KeyBindModel.ConflictingActions(snapshot, a.Id, (int)key, KeyBinds.MayShare);
                foreach (var id in mod)
                    sb.Append(sb.Length > 0 ? "; " : "").Append(KeyBinds.Name(key)).Append(" is also ").Append(KeyBinds.Find(id)?.Label ?? id);
                string game = KeyBinds.GameConflict(a, key);
                if (game.Length > 0) sb.Append(sb.Length > 0 ? "; " : "").Append(KeyBinds.Name(key)).Append(" is the game's ").Append(game);
            }
            if (sb.Length > 0)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Space(206);
                UiStyle.ColorLabel("! " + UiStyle.Sanitize(sb.ToString(), 120), UiStyle.Accent, UiStyle.Small);
                GUILayout.EndHorizontal();
            }
        }
    }
}
