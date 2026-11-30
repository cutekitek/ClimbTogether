using System;
using ClimbTogether.Networking;
using ClimbTogether.UI.Lobby;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ClimbTogether.UI.Voice
{
    /// <summary>
    /// A "PROXIMITY VOICE CHAT" row in the vanilla gamemode setup page's Settings list (the lobby), while in a session.
    /// It is a copy of the panel's own setting-row prefab (<c>UI_GamemodeScreen_Panel.gamemodeSettingAsset</c>) with the
    /// game's <c>UI_GamemodeSetting</c> script removed before it is ever enabled, so it never touches the save; its
    /// Toggle writes <c>[Voice] HostEnabled</c> on the host and is read-only on clients (they show the host's value).
    /// The panel rebuilds its rows (FillSettings destroys them), so the row is re-added when missing (polled, no patch).
    /// </summary>
    internal static class VoiceLobbyRow
    {
        public const string RowName = "ClimbTogether.VoiceSetting";
        private static readonly Color OnColor = new Color(1f, 0.62f, 0f, 1f);
        private static readonly Color OffColor = new Color(0.45f, 0.45f, 0.45f, 1f);

        private static GameObject _row;
        private static Toggle _toggle;
        private static TMP_Text _title, _desc;
        private static Graphic _outline;
        private static float _next;
        private static bool _applying;

        internal static void Update()
        {
            float now = Time.unscaledTime;
            if (now < _next) return;
            _next = now + 0.2f;
            try { Refresh(); }
            catch (Exception e) { CtLog.Debug("[Voice] lobby row: " + e.Message); }
        }

        private static void Refresh()
        {
            UI_GamemodeScreen_Panel panel = null;
            if (Net.Active && GmScreen.InMenu && GmScreen.IsOpen())
            {
                panel = GmScreen.CurrentPanel();
                if (panel != null && (!GmScreen.SetupPageShown(panel) || panel.settingRoot == null || panel.gamemodeSettingAsset == null)) panel = null;
            }
            if (panel == null) { if (_row != null && !Net.Active) Remove(); return; }
            if (_row == null || _row.transform.parent != panel.settingRoot) Build(panel);
            if (_row == null) return;
            Sync();
        }

        private static void Build(UI_GamemodeScreen_Panel panel)
        {
            if (_row != null) Remove();
            var existing = panel.settingRoot.Find(RowName);
            if (existing != null) UnityEngine.Object.Destroy(existing.gameObject);
            var holder = new GameObject("ClimbTogether.CloneHolder");
            holder.SetActive(false);
            try
            {
                var go = UnityEngine.Object.Instantiate(panel.gamemodeSettingAsset.gameObject, holder.transform, false);
                go.name = RowName;
                var src = go.GetComponent<UI_GamemodeSetting>();
                if (src == null) { CtLog.Warn("[Voice] lobby row: the setting prefab has no UI_GamemodeSetting"); UnityEngine.Object.Destroy(go); return; }
                _toggle = src.toggle; _title = src.titleText; _desc = src.descriptionText; _outline = src.outline;
                if (src.unlockHint != null) src.unlockHint.text = "";
                if (src.lockObject != null) src.lockObject.SetActive(false);
                // strip every game script (the row's UI_GamemodeSetting writes the save) before the copy is enabled
                var gameAsm = typeof(UI_GamemodeSetting).Assembly;
                foreach (var mb in go.GetComponentsInChildren<MonoBehaviour>(true))
                    if (mb != null && mb.GetType().Assembly == gameAsm) UnityEngine.Object.DestroyImmediate(mb);
                if (_toggle == null) { UnityEngine.Object.Destroy(go); return; }
                _toggle.onValueChanged = new Toggle.ToggleEvent();
                _toggle.onValueChanged.AddListener(OnToggled);
                go.transform.SetParent(panel.settingRoot, false);
                go.transform.SetAsLastSibling();
                go.SetActive(true);
                _row = go;
                CtLog.Info($"[Voice] lobby row added to '{panel.settingRoot.name}' ({panel.settingRoot.childCount} rows)");
            }
            finally { UnityEngine.Object.Destroy(holder); }
        }

        private static void Sync()
        {
            var s = VoiceChat.Settings;
            bool on = Net.IsHost ? VoiceConfig.HostEnabledValue : VoiceChat.SettingsKnown && s.Enabled;
            float range = Net.IsHost ? VoiceConfig.HostRangeValue : s.Range;
            _applying = true;
            try { if (_toggle.isOn != on) _toggle.SetIsOnWithoutNotify(on); }
            finally { _applying = false; }
            if (_toggle.interactable != Net.IsHost) _toggle.interactable = Net.IsHost;
            if (_title != null && _title.text != "PROXIMITY VOICE CHAT") _title.text = "PROXIMITY VOICE CHAT";
            string desc = $"Hear players within {range:0} m. Volumes: pause menu." + (Net.IsHost ? "" : " Set by the host.");
            if (_desc != null && _desc.text != desc) _desc.text = desc;
            var c = on ? OnColor : OffColor;
            if (_outline != null) _outline.color = c;
            if (_toggle.targetGraphic != null) _toggle.targetGraphic.color = c;
            if (_toggle.graphic != null) _toggle.graphic.color = c;
            if (_title != null) _title.color = on ? Color.white : OffColor;
            if (_desc != null) _desc.color = on ? new Color(0.85f, 0.85f, 0.85f, 1f) : OffColor;
        }

        private static void OnToggled(bool value)
        {
            if (_applying) return;
            if (Net.IsHost && VoiceConfig.HostEnabled != null)
            {
                VoiceConfig.HostEnabled.Value = value;
                CtLog.Info("[Voice] lobby: host set proximity voice chat " + (value ? "ON" : "OFF"));
            }
            else
            {
                Toasts.Show("Proximity voice chat is set by the host");
                _next = 0f;
            }
        }

        /// <summary>Dev: press the row's toggle (same path as a click).</summary>
        internal static string Press()
        {
            if (_row == null || _toggle == null) return "no lobby row";
            if (!_toggle.interactable) { OnToggled(!_toggle.isOn); return "row not interactable (client): " + _toggle.isOn; }
            _toggle.isOn = !_toggle.isOn;
            return "toggled to " + _toggle.isOn;
        }

        internal static string Describe() =>
            _row == null ? "no lobby row" : $"row '{_row.name}' active={_row.activeInHierarchy} on={_toggle?.isOn} interactable={_toggle?.interactable} title='{_title?.text}' desc='{_desc?.text}'";

        internal static void Remove()
        {
            if (_row != null) UnityEngine.Object.Destroy(_row);
            _row = null; _toggle = null; _title = _desc = null; _outline = null;
        }
    }
}
