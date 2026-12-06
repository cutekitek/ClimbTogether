using System;
using System.Collections.Generic;
using System.Linq;
using ClimbTogether.Networking;
using ClimbTogether.UI.Voice;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace ClimbTogether.UI
{
    internal static class MultiplayerMenu
    {
        private static GameUiKit _kit;
        private static string _tab = "session";
        private static Button _tabSession, _tabKeys;
        private static GameObject _sessionPage, _keysPage;

        private static RectTransform _offline, _online;
        private static TMP_InputField _name, _target;
        private static TMP_Text _targetLabel, _transportLabel, _voiceHeader, _warn, _state, _code, _voiceStatus, _players;
        private static Button _steam, _local, _host, _join, _copy, _invite, _leave;
        private static RectTransform _transportRow, _codeRow, _voiceHostRow;
        private static Toggle _voiceOn;
        private static DarkMachine.UI.SubmitSlider _voiceRange;
        private static TMP_Text _voiceRangeValue;
        private static float _copiedUntil;
        private static bool _nameDirty;
        private static bool _lastSteam;
        private static string _steamCode = "", _address;

        private sealed class Row
        {
            public RectTransform Root;
            public TMP_Text Name, Ping, Status;
            public Button Kick, Respawn, Bring, GoTo;
            public byte Peer;
        }
        private static readonly List<Row> _rows = new List<Row>();

        public static bool IsOpen { get; private set; }

        public static string CurrentTab => _tab;

        public static bool SelectTab(string id)
        {
            string t = string.Equals(id, "keys", StringComparison.OrdinalIgnoreCase) ? "keys"
                     : string.Equals(id, "session", StringComparison.OrdinalIgnoreCase) ? "session" : null;
            if (t == null) return false;
            if (t != _tab) KeyBinds.CancelCapture("tab changed");
            _tab = t;
            ApplyTab();
            return true;
        }

        public static void Open()
        {
            if (IsOpen) return;
            if (!Ensure()) return;
            IsOpen = true;
            if (_address == null) _address = DefaultAddress();
            _lastSteam = !IsSteam;
            if (_kit.Source == null) Rebind();
            GameUi.ApplyScale(_kit);
            _kit.Canvas.gameObject.SetActive(true);
            _name.SetTextWithoutNotify(CtConfig.PlayerName?.Value ?? "");
            _nameDirty = false;
            ApplyTab();
            UiInput.SetMenuOpen(true);
            try { EventSystem.current?.SetSelectedGameObject(null); } catch { }
            Refresh();
        }

        public static void Close()
        {
            if (!IsOpen) return;
            KeyBinds.CancelCapture("the menu closed");
            SaveName();
            IsOpen = false;
            if (_kit != null && _kit.Canvas != null) _kit.Canvas.gameObject.SetActive(false);
            try { EventSystem.current?.SetSelectedGameObject(null); } catch { }
            UiInput.SetMenuOpen(false);
        }

        public static void Toggle() { if (IsOpen) Close(); else Open(); }

        internal static void Update()
        {
            if (!IsOpen) return;
            if (_kit == null || _kit.Canvas == null) { IsOpen = false; UiInput.SetMenuOpen(false); return; }
            try { Refresh(); }
            catch (Exception e) { CtLog.Debug("[UI] menu refresh: " + e.Message); }
        }

        private static bool Ensure()
        {
            if (_kit != null && _kit.Canvas != null) return true;
            _kit = GameUi.EnsureKit();
            if (_kit == null)
            {
                Toasts.Error("Multiplayer menu unavailable: " + (GameUi.LastError ?? "the game UI is not loaded yet"));
                return false;
            }
            _rows.Clear();
            try { Build(); }
            catch (Exception e)
            {
                CtLog.Error("[UI] multiplayer menu build", e);
                UnityEngine.Object.Destroy(_kit.Canvas.gameObject);
                _kit = null;
                return false;
            }
            _kit.Canvas.gameObject.SetActive(false);
            CtLog.Info("[UI] multiplayer menu built from the game's settings window");
            return true;
        }

        private static void Build()
        {
            GameUi.Set(_kit.Title, "MULTIPLAYER");
            if (_kit.Close != null) _kit.Close.onClick.AddListener(Close);
            if (_kit.Bar != null)
            {
                _tabSession = GameUi.Button(_kit.Bar, true, "Session", 180f, 50f, () => SelectTab("session"));
                _tabKeys = GameUi.Button(_kit.Bar, true, "Key Bindings", 180f, 50f, () => SelectTab("keys"));
                var flex = new GameObject("CT_Flex", typeof(RectTransform));
                flex.transform.SetParent(_kit.Bar, false);
                GameUi.Size(flex.transform, -1f, 1f);
            }

            _sessionPage = Page("Session");
            BuildSession(_sessionPage.transform);
            _keysPage = Page("Keys");
            KeyBindsTab.Build(_keysPage.transform, _kit.Bar);
        }

        private static void Rebind()
        {
            foreach (var m in Resources.FindObjectsOfTypeAll<UI_SettingsMenu>())
                if (m != null && m.gameObject.scene.IsValid()) { _kit.Source = m.transform; return; }
        }

        private static GameObject Page(string name)
        {
            var go = new GameObject("CT_Page" + name, typeof(RectTransform));
            go.transform.SetParent(_kit.Content, false);
            GameUi.Stretch((RectTransform)go.transform);
            return go;
        }

        private static void ApplyTab()
        {
            if (_kit == null) return;
            bool keys = _tab == "keys";
            GameUi.Show(_sessionPage?.transform, !keys);
            GameUi.Show(_keysPage?.transform, keys);
            GameUi.Select(_tabSession, !keys, true);
            GameUi.Select(_tabKeys, keys, true);
            GameUi.Set(_kit.PageTitle, keys ? "KEY BINDINGS" : "SESSION");
            KeyBindsTab.SetVisible(keys);
        }

        private static void BuildSession(Transform page)
        {
            var cols = GameUi.Box(page, false, 48f, "Columns");
            GameUi.Stretch(cols);
            cols.GetComponent<HorizontalLayoutGroup>().childAlignment = TextAnchor.UpperLeft;

            var left = GameUi.Box(cols, true, 6f, "Left");
            GameUi.Size(left, 380f, -1f);
            var right = GameUi.Box(cols, true, 6f, "Right");
            GameUi.Size(right, -1f, -1f);

            _offline = GameUi.Box(left, true, 6f, "Offline");
            GameUi.Size(_offline, 380f, -1f);
            GameUi.Header(_offline, "Session");
            Label(_offline, "Name");
            _name = GameUi.Input(_offline, "Steam name", 24, 380f, 38f);
            _name.onValueChanged.AddListener(_ => _nameDirty = true);
            _name.onEndEdit.AddListener(_ => SaveName());

            _transportLabel = Label(_offline, "Connection");
            _transportRow = GameUi.Box(_offline, false, 10f, "Transport");
            _steam = GameUi.Button(_transportRow, false, "Steam", 185f, 40f, () => SetTransport(TransportKind.Steam));
            _local = GameUi.Button(_transportRow, false, "Local", 185f, 40f, () => SetTransport(TransportKind.Local));

            GameUi.Space(_offline, 6f);
            _host = GameUi.Button(_offline, true, "Host", 380f, 50f, () => { SaveName(); SessionControl.Host(); });
            GameUi.Space(_offline, 4f);
            _targetLabel = Label(_offline, "Lobby code");
            var joinRow = GameUi.Box(_offline, false, 10f, "Join");
            _target = GameUi.Input(joinRow, "", 64, 250f, 44f);
            _target.onValueChanged.AddListener(v => { if (IsSteam) _steamCode = v; else _address = v; });
            _join = GameUi.Button(joinRow, true, "Join", 120f, 50f, Join);

            _online = GameUi.Box(left, true, 6f, "Online");
            GameUi.Size(_online, 380f, -1f);
            _state = GameUi.Header(_online, "");
            _codeRow = GameUi.Box(_online, false, 10f, "Code");
            var codeLabel = Label(_codeRow, "Join code");
            GameUi.Size(codeLabel, 90f, 40f);
            _code = GameUi.Text(_codeRow, "", 22f, GameUi.White);
            GameUi.Size(_code, 170f, 40f);
            _copy = GameUi.Button(_codeRow, false, "Copy", 100f, 40f, CopyCode);
            GameUi.Space(_online, 4f);
            _invite = GameUi.Button(_online, true, "Invite Friends", 380f, 50f, SessionControl.InviteFriends);
            _leave = GameUi.Button(_online, true, "Leave", 380f, 50f, SessionControl.Leave);
            GameUi.Space(_online, 10f);
            _voiceHeader = GameUi.Header(_online, "Voice Chat");
            _voiceHostRow = GameUi.Box(_online, true, 2f, "VoiceHost");
            _voiceOn = GameUi.Toggle(_voiceHostRow, "Enabled", 380f, on => { if (VoiceConfig.HostEnabled != null) VoiceConfig.HostEnabled.Value = on; });
            _voiceRange = GameUi.SliderRow(_voiceHostRow, "Range", 380f, out _voiceRangeValue);
            if (_voiceRange != null)
            {
                _voiceRange.minValue = VoiceSessionSettings.MinRange;
                _voiceRange.maxValue = VoiceSessionSettings.MaxRange;
                _voiceRange.wholeNumbers = true;
                _voiceRange.onValueChanged.AddListener(v => { if (VoiceConfig.HostRange != null) VoiceConfig.HostRange.Value = VoiceSessionSettings.ClampRange(v); });
            }
            _voiceStatus = Label(_online, "");

            _warn = GameUi.Text(left, "", 17f, GameUi.Bad, TextAlignmentOptions.TopLeft);
            _warn.textWrappingMode = TextWrappingModes.Normal;
            _warn.overflowMode = TextOverflowModes.Overflow;
            GameUi.Size(_warn, 380f, -1f);

            _players = GameUi.Header(right, "Players");
            for (int i = 0; i < NetConst.MaxPlayers; i++) _rows.Add(PlayerRow(right));
        }

        private static TMP_Text Label(Transform parent, string s)
        {
            var t = GameUi.Text(parent, s, 18f, GameUi.Dim);
            GameUi.Size(t, -1f, 24f);
            return t;
        }

        private static Row PlayerRow(Transform parent)
        {
            var r = new Row { Root = GameUi.Box(parent, false, 8f, "Player") };
            GameUi.Size(r.Root, -1f, 38f);
            r.Name = GameUi.Text(r.Root, "", 20f, GameUi.White);
            GameUi.Size(r.Name, 170f, 36f);
            r.Ping = GameUi.Text(r.Root, "", 17f, GameUi.Dim, TextAlignmentOptions.MidlineRight);
            GameUi.Size(r.Ping, 62f, 36f);
            r.Status = GameUi.Text(r.Root, "", 17f, GameUi.Dim);
            GameUi.Size(r.Status, 58f, 36f);
            r.Kick = GameUi.Button(r.Root, false, "Kick", 74f, 32f, () => { if (Net.IsHost) Net.Kick(r.Peer, "Kicked by host"); });
            r.Respawn = GameUi.Button(r.Root, false, "Revive", 74f, 32f,
                () => Toasts.Show(Game.Players.AdminMoves.HostMove(Game.Players.AdminMoves.KRespawn, new[] { r.Peer }, Game.Players.AdminMoves.DefaultAnchor())));
            r.Bring = GameUi.Button(r.Root, false, "Bring", 74f, 32f,
                () => Toasts.Show(Game.Players.AdminMoves.HostMove(Game.Players.AdminMoves.KTeleport, new[] { r.Peer }, Net.LocalPeer)));
            r.GoTo = GameUi.Button(r.Root, false, "Go To", 74f, 32f,
                () => Toasts.Show(Game.Players.AdminMoves.HostMove(Game.Players.AdminMoves.KTeleport, new[] { Net.LocalPeer }, r.Peer)));
            return r;
        }

        private static void Refresh()
        {
            KeyBindsTab.Refresh();
            if (_tab == "keys") return;
            var state = SessionControl.State;
            bool offline = state == SessionState.Offline;
            GameUi.Show(_offline, offline);
            GameUi.Show(_online, !offline);
            if (offline) RefreshOffline(); else RefreshOnline(state);

            var warn = new List<string>();
            if (!PatchVerifier.MultiplayerSafe)
                warn.Add($"Multiplayer is disabled: {PatchVerifier.FailedCritical.Count} critical patch(es) failed for this game version. Update ClimbTogether.");
            string err = SessionControl.LastError;
            if (!string.IsNullOrEmpty(err)) warn.Add(UiStyle.Sanitize(err, 200));
            GameUi.Set(_warn, string.Join("\n", warn));
            GameUi.Show(_warn, warn.Count > 0);

            RefreshPlayers();
        }

        private static void RefreshOffline()
        {
            bool safe = PatchVerifier.MultiplayerSafe;
            bool steam = IsSteam;
            bool hasTransport = CtConfig.Transport != null;
            GameUi.Show(_transportLabel, hasTransport);
            GameUi.Show(_transportRow, hasTransport);
            if (hasTransport)
            {
                GameUi.Select(_steam, CtConfig.EffectiveTransport == TransportKind.Steam, false);
                GameUi.Select(_local, CtConfig.EffectiveTransport == TransportKind.Local, false);
            }
            if (steam != _lastSteam)
            {
                _lastSteam = steam;
                GameUi.Set(_targetLabel, steam ? "Lobby code" : "Address");
                _target.SetTextWithoutNotify(steam ? _steamCode ?? "" : _address ?? "");
                if (_target.placeholder is TMP_Text ph) ph.text = steam ? "Paste a lobby code" : DefaultAddress();
            }
            _host.interactable = safe;
            _join.interactable = safe && (!steam || !string.IsNullOrWhiteSpace(_target.text));
        }

        private static void RefreshOnline(SessionState state)
        {
            bool live = state == SessionState.Hosting || state == SessionState.Connected;
            GameUi.Set(_state, StateText(state), live ? GameUi.Good : GameUi.Accent);

            string code = SessionControl.JoinCode;
            GameUi.Show(_codeRow, !string.IsNullOrEmpty(code));
            GameUi.Set(_code, code ?? "");
            GameUi.SetLabel(_copy, Time.unscaledTime < _copiedUntil ? "Copied" : "Copy");

            GameUi.Show(_invite, IsSteam && live);
            GameUi.SetLabel(_leave, state == SessionState.Hosting ? "Stop Hosting"
                : state == SessionState.Connecting || state == SessionState.Starting ? "Cancel" : "Leave");
            _leave.interactable = state != SessionState.Disconnecting;

            bool voice = Net.Active;
            bool hostCtl = voice && Net.IsHost && VoiceConfig.HostEnabled != null;
            GameUi.Show(_voiceHostRow, hostCtl);
            GameUi.Show(_voiceStatus, voice && !hostCtl);
            GameUi.Show(_voiceHeader, voice);
            if (hostCtl)
            {
                if (_voiceOn.isOn != VoiceConfig.HostEnabledValue) _voiceOn.SetIsOnWithoutNotify(VoiceConfig.HostEnabledValue);
                float r = VoiceConfig.HostRangeValue;
                if (_voiceRange != null && Mathf.Abs(_voiceRange.value - r) > 0.5f) _voiceRange.SetValueWithoutNotify(r);
                GameUi.Set(_voiceRangeValue, r.ToString("0") + " m");
                if (_voiceRange != null) GameUi.Show(_voiceRange.transform.parent.parent, VoiceConfig.HostEnabledValue);
            }
            else if (voice) GameUi.Set(_voiceStatus, VoiceStatus());
        }

        private static string VoiceStatus()
        {
            if (!VoiceChat.SettingsKnown) return "Waiting for the host";
            if (!VoiceChat.Settings.Enabled) return "Disabled by the host";
            if (!VoiceConfig.EnabledValue) return "Off on this PC";
            return $"On, range {VoiceChat.Settings.Range:0} m";
        }

        private static void RefreshPlayers()
        {
            GameUi.Set(_players, $"Players {Math.Max(1, Net.PlayerCount)}/{NetConst.MaxPlayers}");
            int n = 0;
            if (!Net.Active)
            {
                string nm = UiStyle.Sanitize(CtConfig.EffectiveName, 20);
                FillRow(_rows[n++], nm.Length > 0 ? nm : "You", GameUi.Accent, "", "", false, 0, false, false, false, false);
            }
            else
            {
                foreach (var p in Net.Peers.Take(_rows.Count))
                {
                    var np = PlayerRegistry.Get(p.Id);
                    string status = !p.InGame ? "loading" : np == null ? "" : np.Alive ? "alive" : "dead";
                    string name = UiStyle.Sanitize(p.Name, 20);
                    if (name.Length == 0) name = "Player " + p.Id;
                    if (p.IsHost) name += "  (host)";
                    bool host = Net.IsHost, ready = host && np != null && p.InGame;
                    FillRow(_rows[n++], name, p.IsLocal ? GameUi.Accent : GameUi.White, p.IsLocal ? "" : p.RttMs.ToString("0") + " ms",
                        status, np != null && np.Alive, p.Id,
                        host && !p.IsLocal, ready && !np.Alive, ready && !p.IsLocal && np.Alive, ready && !p.IsLocal && np.Alive);
                }
            }
            for (int i = 0; i < _rows.Count; i++) GameUi.Show(_rows[i].Root, i < n);
        }

        private static void FillRow(Row r, string name, Color nameColor, string ping, string status, bool alive, byte peer, bool kick, bool respawn, bool bring, bool goTo)
        {
            r.Peer = peer;
            GameUi.Set(r.Name, name, nameColor);
            GameUi.Set(r.Ping, ping);
            GameUi.Set(r.Status, status, status == "dead" ? GameUi.Bad : alive ? GameUi.Good : GameUi.Dim);
            GameUi.Show(r.Kick, kick);
            GameUi.Show(r.Respawn, respawn);
            GameUi.Show(r.Bring, bring);
            GameUi.Show(r.GoTo, goTo);
        }

        private static void SetTransport(TransportKind k)
        {
            if (CtConfig.Transport != null && CtConfig.Transport.Value != k) CtConfig.Transport.Value = k;
        }

        private static void Join()
        {
            SaveName();
            string t = (_target.text ?? "").Trim();
            if (IsSteam) { if (t.Length > 0) SessionControl.Join(t); }
            else SessionControl.Join(t.Length == 0 ? null : t);
        }

        private static void CopyCode()
        {
            string code = SessionControl.JoinCode;
            if (string.IsNullOrEmpty(code)) return;
            GUIUtility.systemCopyBuffer = code;
            _copiedUntil = Time.unscaledTime + 2f;
        }

        private static void SaveName()
        {
            if (CtConfig.PlayerName == null || _name == null || !_nameDirty) return;
            string n = UiStyle.Sanitize(_name.text, 24);
            if (n != CtConfig.PlayerName.Value) CtConfig.PlayerName.Value = n;
        }

        private static string DefaultAddress()
        {
            string host = CtConfig.LocalAddress?.Value ?? "127.0.0.1";
            int port = CtConfig.LocalPort != null ? CtConfig.EffectivePort : 27777;
            return host.Contains(":") ? host : host + ":" + port;
        }

        private static bool IsSteam =>
            Net.Active || SessionControl.State != SessionState.Offline
                ? (SessionControl.TransportName ?? "").IndexOf("steam", StringComparison.OrdinalIgnoreCase) >= 0
                : CtConfig.Transport != null && CtConfig.EffectiveTransport == TransportKind.Steam;

        internal static string StateText(SessionState s)
        {
            switch (s)
            {
                case SessionState.Offline: return "Offline";
                case SessionState.Starting: return "Starting...";
                case SessionState.Hosting: return "Hosting";
                case SessionState.Connecting: return "Connecting...";
                case SessionState.Connected: return "Connected";
                case SessionState.Disconnecting: return "Disconnecting...";
                default: return s.ToString();
            }
        }

        internal static string Describe()
        {
            if (_kit == null) return "menu not built";
            return $"open={IsOpen} tab={_tab} state={SessionControl.State} name='{_name?.text}' target='{_target?.text}' rows={_rows.Count(r => r.Root.gameObject.activeSelf)}";
        }
    }
}
