using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine.UI;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.UI.Voice
{
    internal static class VoiceUi
    {
        private static Texture2D _dot, _ring, _speaker;
        private static int _pauseId;
        private static Transform _pauseButton;

        internal static bool ForceShow;


        internal static bool PauseListVisible(out string why)
        {
            why = null;
            if (!Net.Active) { why = "not in a session"; return false; }
            if (ForceShow) return true;
            if (MultiplayerMenu.IsOpen) { why = "F7 window open"; return false; }
            if (!Game.World.WorldPause.MenuOpen) { why = "pause menu closed"; return false; }
            GameObject pause = null;
            try { pause = CL_GameManager.gMan != null ? CL_GameManager.gMan.pauseMenu : null; } catch { }
            if (pause == null || !pause.activeInHierarchy) { why = "pause menu not active"; return false; }
            if (pause.GetInstanceID() != _pauseId || _pauseButton == null)
            {
                _pauseId = pause.GetInstanceID();
                _pauseButton = FindResumeButton(pause);
            }
            if (SettingsPaneOpen(out string pane)) { why = "pause sub-page (" + pane + ")"; return false; }
            if (_pauseButton != null && _pauseButton != pause.transform)
            {
                if (!_pauseButton.gameObject.activeInHierarchy) { why = "pause sub-page"; return false; }
                for (var p = _pauseButton; p != null; p = p.parent)
                {
                    var g = p.GetComponent<CanvasGroup>();
                    if (g != null && (!g.interactable || g.alpha < 0.05f)) { why = "pause sub-page (" + p.name + ")"; return false; }
                    if (g != null && g.ignoreParentGroups) break;
                }
            }
            return true;
        }

        internal static UnityEngine.UI.Button FindPauseButton(GameObject pause, string label)
        {
            foreach (var b in pause.GetComponentsInChildren<UnityEngine.UI.Button>(true))
            {
                if (b == null) continue;
                var t = b.GetComponentInChildren<TMPro.TMP_Text>(true);
                if (t != null && string.Equals((t.text ?? "").Trim(), label, StringComparison.OrdinalIgnoreCase)) return b;
            }
            return null;
        }

        private static Transform FindResumeButton(GameObject pause)
        {
            var b = FindPauseButton(pause, "resume");
            CtLog.Info(b != null ? $"[Voice] pause menu main page anchor: '{b.name}' under '{b.transform.parent?.name}'"
                                 : "[Voice] pause menu: no RESUME button found; only the settings pane check applies");
            _settingsPanes.Clear();
            foreach (var g in pause.GetComponentsInChildren<CanvasGroup>(true))
                if (g != null && g.name.IndexOf("Settings", StringComparison.OrdinalIgnoreCase) >= 0) _settingsPanes.Add(g);
            return b != null ? b.transform : pause.transform;
        }

        private static readonly System.Collections.Generic.List<CanvasGroup> _settingsPanes = new System.Collections.Generic.List<CanvasGroup>();

        private static bool SettingsPaneOpen(out string name)
        {
            name = null;
            foreach (var g in _settingsPanes)
                if (g != null && g.gameObject.activeInHierarchy && g.interactable && g.alpha > 0.05f) { name = g.name; return true; }
            return false;
        }


        private sealed class Row
        {
            public RectTransform Root;
            public Image Swatch, Dot;
            public TMP_Text Name, Pct;
            public Button MuteMic, Mode, Mute;
            public DarkMachine.UI.SubmitSlider Volume;
            public RectTransform VolumeBox;
            public byte Peer;
        }

        private static GameObject _panel;
        private static RectTransform _rowsBox;
        private static TMP_Text _status;
        private static readonly List<Row> _rows = new List<Row>();
        private static RectTransform _icons, _micTag;
        private static readonly List<Image> _speakerIcons = new List<Image>();
        private static bool _applying;

        private static void BuildShapes()
        {
            _dot = Hud.Shape((x, y) => x * x + y * y < 0.8f * 0.8f ? 1f : 0f, 32);
            _ring = Hud.Shape((x, y) => { float r = Mathf.Sqrt(x * x + y * y); return r > 0.6f && r < 0.9f ? 1f : 0f; }, 32);
            _speaker = Hud.Shape((x, y) =>
            {
                float ax = Mathf.Abs(y);
                if (x > -0.85f && x < -0.5f && ax < 0.28f) return 1f;
                if (x >= -0.5f && x < -0.05f && ax < 0.28f + (x + 0.5f) * 1.1f) return 1f;
                float r = Mathf.Sqrt((x + 0.1f) * (x + 0.1f) + y * y);
                if (x > 0.05f && Mathf.Abs(Mathf.Atan2(y, x + 0.1f)) < 0.8f && ((r > 0.35f && r < 0.5f) || (r > 0.65f && r < 0.8f))) return 1f;
                return 0f;
            }, 48);
        }

        internal static void LateUpdate()
        {
            bool active = Net.Active;
            if (!active && _icons == null) return;
            if (!Hud.Ensure()) return;
            if (_dot == null) BuildShapes();
            if (_icons == null)
            {
                _icons = Hud.Node(Hud.Root, "VoiceIcons", Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero);
                _icons.anchorMax = Vector2.one;
                _icons.SetAsFirstSibling();
            }
            int used = 0;
            try { if (active) used = HeadIcons(); } catch (Exception e) { CtLog.Debug("[Voice] head icons: " + e.Message); }
            for (int i = used; i < _speakerIcons.Count; i++) Hud.Show(_speakerIcons[i], false);
            SelfTag(active && VoiceConfig.IndicatorsValue && VoiceChat.Capturing && VoiceChat.Transmitting);
            bool list = active && PauseListVisible(out _);
            if (list && _panel == null) BuildPanel();
            Hud.Show(_panel, list);
            if (list) RefreshPanel();
        }

        private static int HeadIcons()
        {
            if (!VoiceConfig.IndicatorsValue) return 0;
            var cam = Pings.WorldCamera();
            if (cam == null) return 0;
            int used = 0;
            foreach (var kv in VoiceChat.Speakers)
            {
                if (!VoiceChat.HeardNow(kv.Key)) continue;
                if (!Game.Players.RemotePlayers.All.TryGetValue(kv.Key, out var rp) || rp?.Avatar == null || !rp.Avatar.Visible) continue;
                var vp = cam.WorldToViewportPoint(rp.Avatar.HeadPosition + Vector3.up * 0.45f);
                if (vp.z <= 0.1f || vp.z > 120f) continue;
                if (used >= _speakerIcons.Count)
                {
                    var img = Hud.Image(_icons, Hud.Sprite(_speaker), Color.white, "Speaker");
                    img.rectTransform.anchorMin = img.rectTransform.anchorMax = Vector2.zero;
                    img.rectTransform.sizeDelta = new Vector2(22f, 22f);
                    img.gameObject.AddComponent<Shadow>().effectDistance = new Vector2(1f, -1f);
                    _speakerIcons.Add(img);
                }
                var icon = _speakerIcons[used++];
                Hud.Show(icon, true);
                float half = Mathf.Max(2, (rp.Name ?? "").Length) * 5.6f;
                icon.rectTransform.anchoredPosition = Hud.FromViewport(vp) + new Vector2(-half - 17f, 12f);
                icon.color = PeerPalette.Of(kv.Key);
            }
            return used;
        }

        private static void SelfTag(bool on)
        {
            if (on && _micTag == null)
            {
                _micTag = Hud.Node(Hud.Root, "MicTag", Vector2.zero, Vector2.zero, new Vector2(20f, 66f), new Vector2(86f, 28f));
                Hud.Band(_micTag, 0.72f);
                var d = Hud.Image(_micTag, Hud.Sprite(_dot), GameUi.Good, "Dot");
                d.rectTransform.anchorMin = d.rectTransform.anchorMax = new Vector2(0f, 0.5f);
                d.rectTransform.sizeDelta = new Vector2(14f, 14f);
                d.rectTransform.anchoredPosition = new Vector2(16f, 0f);
                var t = Hud.Text(_micTag, 18f, GameUi.Good, TextAlignmentOptions.MidlineLeft, false);
                GameUi.Stretch(t.rectTransform);
                t.rectTransform.offsetMin = new Vector2(30f, 0f);
                t.text = "MIC";
            }
            Hud.Show(_micTag, on);
        }

        private static void BuildPanel()
        {
            var kit = GameUi.Kit;
            _panel = GameUi.Instance(kit.PaneTemplate, Hud.Root, "VoicePanel");
            var rt = (RectTransform)_panel.transform;
            rt.anchorMin = rt.anchorMax = new Vector2(1f, 1f);
            rt.pivot = new Vector2(1f, 1f);
            rt.anchoredPosition = new Vector2(-36f, -0.15f * Hud.H);
            rt.localScale = Vector3.one * 0.8f;
            foreach (var n in new[] { "Tab Selection Hor", "Save And Close", "Tab Title" })
            {
                var t = rt.Find(n);
                if (t != null) UnityEngine.Object.Destroy(t.gameObject);
            }
            GameUi.Set(rt.Find("Overview Titles/Title Text")?.GetComponent<TMP_Text>(), "VOICE");
            var content = new GameObject("CT_Content", typeof(RectTransform));
            content.transform.SetParent(rt, false);
            var c = (RectTransform)content.transform;
            c.anchorMin = Vector2.zero;
            c.anchorMax = Vector2.one;
            c.offsetMin = new Vector2(46f, 28f);
            c.offsetMax = new Vector2(-46f, -114f);
            var box = GameUi.Box(c, true, 4f, "Rows");
            GameUi.Stretch(box);
            _status = GameUi.Text(box, "", 18f, GameUi.Dim);
            GameUi.Size(_status, -1f, 28f);
            _rowsBox = box;
            _rows.Clear();
            var sep = rt.Find("Seperator Line");
            if (sep != null) sep.SetAsLastSibling();
        }

        private static Row NewRow()
        {
            var r = new Row { Root = GameUi.Box(_rowsBox, false, 10f, "Player") };
            try { FillNewRow(r); }
            catch { UnityEngine.Object.Destroy(r.Root.gameObject); throw; }
            _rows.Add(r);
            return r;
        }

        private static void FillNewRow(Row r)
        {
            GameUi.Size(r.Root, -1f, 40f);
            r.Swatch = Hud.Image(r.Root, null, Color.white, "Swatch");
            GameUi.Size(r.Swatch, 6f, 26f);
            r.Dot = Hud.Image(r.Root, Hud.Sprite(_dot), Color.white, "Talk");
            GameUi.Size(r.Dot, 14f, 14f);
            r.Name = GameUi.Text(r.Root, "", 20f, GameUi.White);
            GameUi.Size(r.Name, 190f, 36f);
            r.MuteMic = GameUi.Button(r.Root, false, "Mute Mic", 150f, 34f, () =>
            {
                if (VoiceConfig.MicMuted == null) return;
                VoiceConfig.MicMuted.Value = !VoiceConfig.MicMutedValue;
                CtLog.Info("[Voice] mic " + (VoiceConfig.MicMuted.Value ? "muted" : "unmuted") + " from the player list");
            });
            r.Mode = GameUi.Button(r.Root, false, "", 190f, 34f, () =>
            {
                if (VoiceConfig.InputMode != null) VoiceConfig.InputMode.Value = (VoiceInputMode)(((int)VoiceConfig.ModeValue + 1) % 3);
            });
            r.VolumeBox = GameUi.Box(r.Root, false, 8f, "Volume");
            GameUi.Size(r.VolumeBox, 220f, 36f);
            r.Volume = GameUi.Slider(r.VolumeBox, 160f);
            r.Pct = GameUi.Text(r.VolumeBox, "", 17f, GameUi.Dim, TextAlignmentOptions.MidlineRight);
            GameUi.Size(r.Pct, 52f, 36f);
            if (r.Volume != null)
            {
                r.Volume.minValue = 0f;
                r.Volume.maxValue = VoicePlayerPrefs.MaxVolume;
                r.Volume.onValueChanged.AddListener(v =>
                {
                    if (_applying) return;
                    var p = Net.GetPeer(r.Peer);
                    if (p != null) SetPlayer(p, Mathf.Round(v * 20f) / 20f, VoiceConfig.Prefs.Get(VoiceChat.KeyOf(p)).Muted);
                });
            }
            r.Mute = GameUi.Button(r.Root, false, "Mute", 110f, 34f, () =>
            {
                var p = Net.GetPeer(r.Peer);
                if (p == null) return;
                var e = VoiceConfig.Prefs.Get(VoiceChat.KeyOf(p));
                SetPlayer(p, e.Volume, !e.Muted);
            });
        }

        private static void RefreshPanel()
        {
            bool on = VoiceChat.SettingsKnown && VoiceChat.Settings.Enabled && VoiceConfig.EnabledValue;
            string status = !VoiceChat.SettingsKnown ? "Waiting for the host"
                : !VoiceChat.Settings.Enabled ? "Voice chat is disabled by the host"
                : !VoiceConfig.EnabledValue ? "Voice chat is off on this PC"
                : VoiceConfig.MicMutedValue ? $"Range {VoiceChat.Settings.Range:0} m  -  your mic is muted"
                : VoiceChat.Capturing ? $"Range {VoiceChat.Settings.Range:0} m"
                : $"Range {VoiceChat.Settings.Range:0} m  -  mic closed: {VoiceChat.CaptureWhyOff}";
            GameUi.Set(_status, status);

            var peers = Net.Peers;
            int n = 0;
            _applying = true;
            try
            {
                foreach (var p in peers)
                {
                    if (p == null) continue;
                    var r = n < _rows.Count ? _rows[n] : NewRow();
                    n++;
                    r.Peer = p.Id;
                    Hud.Show(r.Root, true);
                    r.Swatch.color = PeerPalette.Of(p.Id);
                    bool speaking = on && VoiceChat.IsSpeaking(p.Id);
                    r.Dot.sprite = Hud.Sprite(speaking ? _dot : _ring);
                    r.Dot.color = speaking ? GameUi.Good : new Color(1f, 1f, 1f, 0.25f);
                    string name = UiStyle.Sanitize(p.Name, 18);
                    if (name.Length == 0) name = "Player " + p.Id;
                    if (p.IsHost) name += "  (host)";
                    GameUi.Set(r.Name, name, p.IsLocal ? GameUi.Accent : GameUi.White);
                    Hud.Show(r.MuteMic, p.IsLocal);
                    Hud.Show(r.Mode, p.IsLocal);
                    Hud.Show(r.VolumeBox, !p.IsLocal);
                    Hud.Show(r.Mute, !p.IsLocal);
                    if (p.IsLocal)
                    {
                        r.MuteMic.interactable = r.Mode.interactable = on;
                        GameUi.SetLabel(r.MuteMic, VoiceConfig.MicMutedValue ? "Unmute Mic" : "Mute Mic");
                        GameUi.SetLabel(r.Mode, ModeText(VoiceConfig.ModeValue));
                    }
                    else
                    {
                        var e = VoiceConfig.Prefs.Get(VoiceChat.KeyOf(p));
                        if (r.Volume != null)
                        {
                            r.Volume.interactable = on;
                            if (Mathf.Abs(r.Volume.value - e.Volume) > 0.004f) r.Volume.SetValueWithoutNotify(e.Volume);
                        }
                        GameUi.Set(r.Pct, Mathf.RoundToInt(e.Volume * 100f) + "%");
                        r.Mute.interactable = on;
                        GameUi.SetLabel(r.Mute, e.Muted ? "Unmute" : "Mute");
                    }
                }
            }
            finally { _applying = false; }
            for (int i = n; i < _rows.Count; i++) Hud.Show(_rows[i].Root, false);
            var rt = (RectTransform)_panel.transform;
            float h = 114f + 28f + 32f + n * 44f + 30f;
            if (Mathf.Abs(rt.sizeDelta.y - h) > 0.5f) rt.sizeDelta = new Vector2(760f, h);
        }

        private static string ModeText(VoiceInputMode m) =>
            m == VoiceInputMode.PushToTalk ? "Push-to-talk (" + KeyBinds.Name(VoiceConfig.PttKeyValue) + ")" : m == VoiceInputMode.Off ? "Listen only" : "Voice activity";

        internal static string StatusLine()
        {
            if (!VoiceChat.SettingsKnown) return "waiting for the host";
            if (!VoiceChat.Settings.Enabled) return "disabled by the host";
            if (!VoiceConfig.EnabledValue) return "off on this PC";
            return $"on, range {VoiceChat.Settings.Range:0} m";
        }

        internal static void SetPlayer(NetPeerInfo p, float volume, bool muted)
        {
            VoiceConfig.Prefs.Set(VoiceChat.KeyOf(p), volume, muted);
            VoiceConfig.SavePrefs();
            CtLog.Info($"[Voice] {p.Name}#{p.Id}: volume {volume * 100f:0}% {(muted ? "muted" : "unmuted")}");
        }
    }
}
