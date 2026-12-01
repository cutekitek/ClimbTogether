using System;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.UI.Voice
{
    /// <summary>
    /// Voice UI (IMGUI, UiStyle look):
    /// <list type="bullet">
    /// <item>the pause-menu player list: every player (you included) with colour, name, speaking dot, a volume slider
    /// (0-200 %) and a mute button, plus your microphone mute and input mode. Shown while the vanilla pause menu's main
    /// page is open in a session, also when the host has voice off (controls greyed out). Volumes and mutes are saved
    /// per player (SteamID, else name) in <c>[Voice] PlayerSettings</c>;</item>
    /// <item>a speaker icon above the head of each remote player you hear right now, and a microphone tag in the
    /// lower left while you transmit;</item>
    /// <item>the host's voice settings in the F7 window (<see cref="DrawHostSettings"/>).</item>
    /// </list>
    /// </summary>
    internal static class VoiceUi
    {
        private const float PanelWidth = 610f;
        private static Texture2D _dot, _ring, _speaker;
        private static GUIStyle _name, _pct, _tag, _btn, _slider, _thumb;
        private static int _pauseId;
        private static Transform _pauseButton;

        /// <summary>Dev / screenshot: show the list without the pause menu.</summary>
        internal static bool ForceShow;

        // ---------------------------------------------------------------- visibility

        /// <summary>The vanilla pause menu's main page is visible in a session (not a settings sub-page).</summary>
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
            // RESUME sits in the main page's button group: hidden / not interactable = a sub-page (settings) is open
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

        /// <summary>A pause-menu button by its label (RESUME / SETTINGS; the game is English only), else null.</summary>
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

        /// <summary>The pause menu's RESUME button (main page anchor). Null when not found: then only the settings
        /// pane check applies.</summary>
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

        /// <summary>A settings pane under the pause menu is open (shown and interactable).</summary>
        private static bool SettingsPaneOpen(out string name)
        {
            name = null;
            foreach (var g in _settingsPanes)
                if (g != null && g.gameObject.activeInHierarchy && g.interactable && g.alpha > 0.05f) { name = g.name; return true; }
            return false;
        }

        // ---------------------------------------------------------------- assets

        private static Texture2D Shape(Func<float, float, float> cov, int size = 32)
        {
            var t = new Texture2D(size, size, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            var px = new Color32[size * size];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float a = 0f;
                    for (int sy = 0; sy < 3; sy++)
                        for (int sx = 0; sx < 3; sx++)
                            a += cov((x + (sx + 0.5f) / 3f) / size * 2f - 1f, (y + (sy + 0.5f) / 3f) / size * 2f - 1f);
                    px[y * size + x] = new Color32(255, 255, 255, (byte)Mathf.Clamp(a / 9f * 255f, 0f, 255f));
                }
            t.SetPixels32(px);
            t.Apply();
            return t;
        }

        private static void Build()
        {
            _dot = Shape((x, y) => x * x + y * y < 0.8f * 0.8f ? 1f : 0f);
            _ring = Shape((x, y) => { float r = Mathf.Sqrt(x * x + y * y); return r > 0.6f && r < 0.9f ? 1f : 0f; });
            // speaker: a box + cone on the left, two arcs on the right (texture y grows upward)
            _speaker = Shape((x, y) =>
            {
                float ax = Mathf.Abs(y);
                if (x > -0.85f && x < -0.5f && ax < 0.28f) return 1f;
                if (x >= -0.5f && x < -0.05f && ax < 0.28f + (x + 0.5f) * 1.1f) return 1f;
                float r = Mathf.Sqrt((x + 0.1f) * (x + 0.1f) + y * y);
                if (x > 0.05f && Mathf.Abs(Mathf.Atan2(y, x + 0.1f)) < 0.8f && ((r > 0.35f && r < 0.5f) || (r > 0.65f && r < 0.8f))) return 1f;
                return 0f;
            }, 48);
            _slider = new GUIStyle(GUI.skin.horizontalSlider) { fixedHeight = 8f, border = new RectOffset(1, 1, 1, 1), margin = new RectOffset(4, 4, 9, 4) };
            _slider.normal.background = UiStyle.TexBgLight;
            _thumb = new GUIStyle(GUI.skin.horizontalSliderThumb) { fixedWidth = 12f, fixedHeight = 18f, border = new RectOffset(1, 1, 1, 1) };
            _thumb.normal.background = UiStyle.TexActive; _thumb.hover.background = UiStyle.TexWhite; _thumb.active.background = UiStyle.TexWhite;
            _name = new GUIStyle(UiStyle.Label) { fontSize = 15, alignment = TextAnchor.MiddleLeft };
            _pct = new GUIStyle(UiStyle.Small) { alignment = TextAnchor.MiddleRight };
            _tag = new GUIStyle(UiStyle.Label) { fontSize = 13, alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold };
            _btn = new GUIStyle(UiStyle.Button) { fontSize = 13, padding = new RectOffset(6, 6, 3, 3) };
        }

        private static void Tinted(Rect r, Texture2D t, Color c)
        {
            var old = GUI.color; GUI.color = c; GUI.DrawTexture(r, t); GUI.color = old;
        }

        internal static Color ColorOf(byte peer)
        {
            var pal = Game.Players.RemoteAvatar.PeerColors;
            return pal[peer % pal.Length];
        }

        // ---------------------------------------------------------------- drawing (inside UiStyle.Begin/End)

        internal static void Draw()
        {
            if (!Net.Active) return;
            if (_dot == null) Build();
            try { DrawHeadIcons(); } catch (Exception e) { CtLog.Debug("[Voice] head icons: " + e.Message); }
            DrawSelfTag();
            if (PauseListVisible(out _)) DrawPlayerList();
        }

        private static void DrawHeadIcons()
        {
            if (!VoiceConfig.IndicatorsValue || Event.current.type != EventType.Repaint) return;
            var cam = Pings.WorldCamera();
            if (cam == null) return;
            foreach (var kv in VoiceChat.Speakers)
            {
                if (!VoiceChat.HeardNow(kv.Key)) continue;
                if (!Game.Players.RemotePlayers.All.TryGetValue(kv.Key, out var rp) || rp?.Avatar == null || !rp.Avatar.Visible) continue;
                // left of the nameplate (Players module: centred at head + 0.45 m, bold ~18 px at 1080p)
                var vp = cam.WorldToViewportPoint(rp.Avatar.HeadPosition + Vector3.up * 0.45f);
                if (vp.z <= 0.1f || vp.z > 120f) continue;
                float size = 22f;
                float half = Mathf.Max(2, (rp.Name ?? "").Length) * 5.6f;
                float x = vp.x * UiStyle.Width - half - size * 0.5f - 6f, y = (1f - vp.y) * UiStyle.Height - 10f;
                var col = ColorOf(kv.Key);
                Tinted(new Rect(x - size / 2f + 1f, y - size / 2f + 1f, size, size), _speaker, new Color(0, 0, 0, 0.6f));
                Tinted(new Rect(x - size / 2f, y - size / 2f, size, size), _speaker, col);
            }
        }

        private static void DrawSelfTag()
        {
            if (!VoiceConfig.IndicatorsValue || Event.current.type != EventType.Repaint) return;
            if (!VoiceChat.Capturing) return;
            bool tx = VoiceChat.Transmitting;
            if (!tx) return;
            var r = new Rect(18f, UiStyle.Height - 64f, 96f, 26f);
            GUI.Box(r, GUIContent.none, UiStyle.Box);
            Tinted(new Rect(r.x + 6f, r.y + 5f, 16f, 16f), _dot, UiStyle.Good);
            UiStyle.ShadowLabel(new Rect(r.x + 24f, r.y, r.width - 26f, r.height), "MIC", _tag, UiStyle.Good);
        }

        private static string ModeText(VoiceInputMode m) =>
            m == VoiceInputMode.PushToTalk ? "PUSH-TO-TALK (" + VoiceConfig.PttKeyValue + ")" : m == VoiceInputMode.Off ? "LISTEN ONLY" : "VOICE ACTIVITY";

        internal static string StatusLine()
        {
            if (!VoiceChat.SettingsKnown) return "waiting for the host";
            if (!VoiceChat.Settings.Enabled) return "DISABLED BY THE HOST";
            if (!VoiceConfig.EnabledValue) return "OFF ON THIS PC ([Voice] Enabled)";
            return $"ON  range {VoiceChat.Settings.Range:0} m";
        }

        private static void DrawPlayerList()
        {
            var peers = Net.Peers;
            float rowH = 34f;
            float h = 76f + rowH * peers.Count + 30f;
            var area = new Rect(UiStyle.Width - PanelWidth - 36f, Mathf.Max(24f, UiStyle.Height * 0.16f), PanelWidth, h);
            bool on = VoiceChat.SettingsKnown && VoiceChat.Settings.Enabled && VoiceConfig.EnabledValue;
            GUILayout.BeginArea(area, UiStyle.Window);
            GUILayout.BeginHorizontal();
            GUILayout.Label("PLAYERS // VOICE", UiStyle.Title);
            GUILayout.FlexibleSpace();
            UiStyle.ColorLabel(StatusLine(), on ? UiStyle.Good : UiStyle.Dim, UiStyle.Small);
            GUILayout.EndHorizontal();
            GUILayout.Space(6);

            foreach (var p in peers)
            {
                if (p == null) continue;
                GUILayout.BeginHorizontal(GUILayout.Height(rowH - 4f));
                var sw = GUILayoutUtility.GetRect(16f, 16f, GUILayout.Width(16f), GUILayout.Height(rowH - 4f));
                Tinted(new Rect(sw.x, sw.y + (sw.height - 14f) / 2f, 14f, 14f), UiStyle.TexWhite, ColorOf(p.Id));
                GUILayout.Space(4);
                bool speaking = on && VoiceChat.IsSpeaking(p.Id);
                var dr = GUILayoutUtility.GetRect(14f, 14f, GUILayout.Width(14f), GUILayout.Height(rowH - 4f));
                var dotR = new Rect(dr.x, dr.y + (dr.height - 12f) / 2f, 12f, 12f);
                if (speaking) Tinted(dotR, _dot, UiStyle.Good); else Tinted(dotR, _ring, new Color(1f, 1f, 1f, 0.25f));
                GUILayout.Space(4);
                string name = UiStyle.Sanitize(p.Name, 18);
                if (name.Length == 0) name = "Player " + p.Id;
                if (p.IsHost) name += " [H]";
                var old = _name.normal.textColor;
                _name.normal.textColor = p.IsLocal ? UiStyle.Accent : UiStyle.Text;
                GUILayout.Label(p.IsLocal ? name + " (you)" : name, _name, GUILayout.Width(170f), GUILayout.Height(rowH - 4f));
                _name.normal.textColor = old;

                GUI.enabled = on;
                if (p.IsLocal) DrawSelfControls();
                else DrawPeerControls(p);
                GUI.enabled = true;
                GUILayout.EndHorizontal();
            }

            GUILayout.FlexibleSpace();
            string hint = !on ? "Voice chat is off: the microphone stays closed." :
                VoiceConfig.MicMutedValue ? "Your microphone is muted." :
                VoiceChat.Capturing ? "Mic: " + ModeText(VoiceConfig.ModeValue) + (VoiceConfig.ModeValue == VoiceInputMode.VoiceActivity ? $" ({VoiceConfig.ThresholdValue:0} dB)" : "") :
                "Mic closed: " + VoiceChat.CaptureWhyOff;
            GUILayout.Label(hint, UiStyle.Small);
            GUILayout.EndArea();
        }

        private static void DrawSelfControls()
        {
            bool muted = VoiceConfig.MicMutedValue;
            if (GUILayout.Button(muted ? "UNMUTE MIC" : "MUTE MIC", _btn, GUILayout.Width(120f), GUILayout.Height(26f)) && VoiceConfig.MicMuted != null)
            {
                VoiceConfig.MicMuted.Value = !muted;
                CtLog.Info("[Voice] mic " + (VoiceConfig.MicMuted.Value ? "muted" : "unmuted") + " from the player list");
            }
            var mode = VoiceConfig.ModeValue;
            string label = mode == VoiceInputMode.PushToTalk ? "PTT " + VoiceConfig.PttKeyValue : mode == VoiceInputMode.Off ? "LISTEN" : "VOICE ACT.";
            if (GUILayout.Button(label, _btn, GUILayout.Width(140f), GUILayout.Height(26f)) && VoiceConfig.InputMode != null)
                VoiceConfig.InputMode.Value = (VoiceInputMode)(((int)mode + 1) % 3);
        }

        private static void DrawPeerControls(NetPeerInfo p)
        {
            string key = VoiceChat.KeyOf(p);
            var e = VoiceConfig.Prefs.Get(key);
            GUILayout.BeginVertical(GUILayout.Width(150f));
            GUILayout.Space(2f);
            float v = GUILayout.HorizontalSlider(e.Volume, 0f, VoicePlayerPrefs.MaxVolume, _slider, _thumb, GUILayout.Width(146f));
            GUILayout.EndVertical();
            GUILayout.Label(Mathf.RoundToInt(v * 100f) + "%", _pct, GUILayout.Width(48f), GUILayout.Height(26f));
            bool muted = e.Muted;
            if (GUILayout.Button(muted ? "UNMUTE" : "MUTE", _btn, GUILayout.Width(80f), GUILayout.Height(26f))) muted = !muted;
            GUILayout.Label(AgcText(p.Id), _pct, GUILayout.Width(62f), GUILayout.Height(26f));
            if (Mathf.Abs(v - e.Volume) > 0.004f || muted != e.Muted) SetPlayer(p, Mathf.Round(v * 20f) / 20f, muted);
        }

        /// <summary>The receiver auto gain currently levelling this player ("AGC +9 dB"), or "AGC off".</summary>
        internal static string AgcText(byte peer)
        {
            if (!VoiceConfig.AutoGainValue) return "AGC off";
            if (!VoiceChat.Speakers.TryGetValue(peer, out var sp) || sp.Frames == 0) return "AGC -";
            return "AGC " + sp.Agc.GainDb.ToString("+0;-0;0");
        }

        internal static void SetPlayer(NetPeerInfo p, float volume, bool muted)
        {
            VoiceConfig.Prefs.Set(VoiceChat.KeyOf(p), volume, muted);
            VoiceConfig.SavePrefs();
            CtLog.Info($"[Voice] {p.Name}#{p.Id}: volume {volume * 100f:0}% {(muted ? "muted" : "unmuted")}");
        }

        // ---------------------------------------------------------------- F7 window section

        /// <summary>Host: voice on/off and range. Clients: the host's values, read-only.</summary>
        internal static void DrawHostSettings()
        {
            if (!Net.Active) return;
            GUILayout.Space(6);
            GUILayout.BeginHorizontal();
            GUILayout.Label("Voice chat", UiStyle.Label, GUILayout.Width(110));
            if (Net.IsHost && VoiceConfig.HostEnabled != null)
            {
                bool en = VoiceConfig.HostEnabled.Value;
                if (GUILayout.Button(en ? "[ON]" : "OFF", UiStyle.Button, GUILayout.Width(70))) VoiceConfig.HostEnabled.Value = !en;
                GUILayout.Label("range", UiStyle.Small, GUILayout.Width(48));
                if (GUILayout.Button("-", UiStyle.Button, GUILayout.Width(30))) VoiceConfig.HostRange.Value = VoiceSessionSettings.ClampRange(VoiceConfig.HostRange.Value - 5f);
                GUILayout.Label(VoiceConfig.HostRangeValue.ToString("0") + " m", UiStyle.Label, GUILayout.Width(60));
                if (GUILayout.Button("+", UiStyle.Button, GUILayout.Width(30))) VoiceConfig.HostRange.Value = VoiceSessionSettings.ClampRange(VoiceConfig.HostRange.Value + 5f);
            }
            else GUILayout.Label(StatusLine() + "  (set by the host)", UiStyle.Small);
            GUILayout.FlexibleSpace();
            GUILayout.Label("players & volumes: pause menu", UiStyle.Small);
            GUILayout.EndHorizontal();
        }
    }
}
