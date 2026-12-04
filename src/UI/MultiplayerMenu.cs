using System;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.UI
{
    /// <summary>
    /// The multiplayer window (F7 / injected MULTIPLAYER button): session state, host/join/leave, join code,
    /// invite, player list and errors. Works offline; drives the session only through <see cref="SessionControl"/>.
    /// </summary>
    internal static class MultiplayerMenu
    {
        private const int WindowId = 0x5C7A11;
        private static Rect _rect = new Rect(0, 0, 820, 640); // wide enough for the host admin buttons in the player list
        private static bool _placed;
        private static string _address;
        private static string _steamCode = "";
        private static string _name;
        private static string _copiedNote;
        private static float _copiedUntil;
        private static Vector2 _scroll;
        private static bool _focusPending;

        public static bool IsOpen { get; private set; }

        // ---- tabs: SESSION (built in) first, then registered ones in registration order (KEY BINDINGS, UiModule.Init)
        private sealed class Tab { public string Id, Title; public Action Draw; }
        private static readonly System.Collections.Generic.List<Tab> _tabs = new System.Collections.Generic.List<Tab>
        {
            new Tab { Id = "session", Title = "SESSION" },
        };
        private static int _tab;

        /// <summary>Adds a tab to the window (once per id). <paramref name="draw"/> is called inside the window's layout.</summary>
        public static void RegisterTab(string id, string title, Action draw)
        {
            foreach (var t in _tabs) if (t.Id == id) return;
            _tabs.Add(new Tab { Id = id, Title = title, Draw = draw });
        }

        /// <summary>Id of the selected tab.</summary>
        public static string CurrentTab => _tabs[Mathf.Clamp(_tab, 0, _tabs.Count - 1)].Id;

        /// <summary>Selects a tab by id (false if there is none). A pending key capture is cancelled.</summary>
        public static bool SelectTab(string id)
        {
            for (int i = 0; i < _tabs.Count; i++)
                if (string.Equals(_tabs[i].Id, id, StringComparison.OrdinalIgnoreCase))
                {
                    if (i != _tab) KeyBinds.CancelCapture("tab changed");
                    _tab = i;
                    return true;
                }
            return false;
        }

        public static void Open()
        {
            if (IsOpen) return;
            IsOpen = true;
            _focusPending = true;
            if (_address == null) _address = DefaultAddress();
            if (_name == null) _name = CtConfig.PlayerName?.Value ?? "";
            UiInput.SetMenuOpen(true);
        }

        public static void Close()
        {
            if (!IsOpen) return;
            KeyBinds.CancelCapture("the menu closed");
            IsOpen = false;
            GUIUtility.keyboardControl = 0;
            UiInput.SetMenuOpen(false);
        }

        public static void Toggle() { if (IsOpen) Close(); else Open(); }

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

        internal static void Draw()
        {
            if (!IsOpen) return;
            if (!_placed)
            {
                _placed = true;
                _rect.x = (UiStyle.Width - _rect.width) * 0.5f;
                _rect.y = Mathf.Max(20f, (UiStyle.Height - _rect.height) * 0.5f);
            }
            _rect = GUI.Window(WindowId, _rect, DrawWindow, GUIContent.none, UiStyle.Window);
            _rect.x = Mathf.Clamp(_rect.x, 0f, Mathf.Max(0f, UiStyle.Width - _rect.width));
            _rect.y = Mathf.Clamp(_rect.y, 0f, Mathf.Max(0f, UiStyle.Height - 40f));
            if (_focusPending) { _focusPending = false; GUI.FocusWindow(WindowId); }
        }

        private static void DrawWindow(int id)
        {
            var state = SessionControl.State;
            bool offline = state == SessionState.Offline;

            // ---- title bar
            GUILayout.BeginHorizontal();
            GUILayout.Label("CLIMBTOGETHER // MULTIPLAYER", UiStyle.Title);
            GUILayout.FlexibleSpace();
            GUI.enabled = !KeyBinds.Capturing;
            if (GUILayout.Button("X", UiStyle.Button, GUILayout.Width(34))) Close();
            GUILayout.EndHorizontal();
            GUILayout.Space(4);

            // ---- tab row (selected tab in brackets, like the other selectors of this window)
            GUILayout.BeginHorizontal();
            for (int i = 0; i < _tabs.Count; i++)
            {
                bool sel = i == _tab;
                if (GUILayout.Button(sel ? "[" + _tabs[i].Title + "]" : _tabs[i].Title, UiStyle.Button, GUILayout.Width(190)) && !sel)
                    SelectTab(_tabs[i].Id);
            }
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            GUI.enabled = true;
            GUILayout.Space(6);

            var tab = _tabs[Mathf.Clamp(_tab, 0, _tabs.Count - 1)];
            if (tab.Draw != null)
            {
                try { tab.Draw(); }
                catch (Exception e) { CtLog.Debug("[UI] tab " + tab.Id + ": " + e.Message); }
            }
            else DrawSessionTab(state, offline);

            GUILayout.FlexibleSpace();
            GUILayout.Label($"{KeyBinds.Name(CtConfig.MenuKey != null ? CtConfig.MenuKey.Value : KeyCode.F7)} menu  |  {KeyBinds.Name(UiConfig.ChatKeyValue)} chat  |  {KeyBinds.Name(UiConfig.OverlayKeyValue)} net stats  |  Esc close", UiStyle.Small);
            GUI.DragWindow(new Rect(0, 0, 10000, 36));
        }

        private static void DrawSessionTab(SessionState state, bool offline)
        {
            // ---- status line
            GUILayout.BeginHorizontal();
            UiStyle.ColorLabel("STATE  " + StateText(state), StateColor(state), UiStyle.Header);
            GUILayout.FlexibleSpace();
            GUILayout.Label("transport: " + (offline ? CtConfig.EffectiveTransport.ToString() : SessionControl.TransportName), UiStyle.Small);
            GUILayout.EndHorizontal();

            if (!PatchVerifier.MultiplayerSafe)
            {
                GUILayout.Space(4);
                UiStyle.ColorLabel($"MULTIPLAYER DISABLED: {PatchVerifier.FailedCritical.Count} critical patch(es) failed for this game version. " +
                                   "Update ClimbTogether. Single player is unaffected.", UiStyle.Bad, UiStyle.Warn);
            }

            string err = SessionControl.LastError;
            if (!string.IsNullOrEmpty(err))
            {
                GUILayout.Space(2);
                UiStyle.ColorLabel("Last error: " + UiStyle.Sanitize(err, 200), UiStyle.Bad, UiStyle.Warn);
            }

            GUILayout.Space(8);
            if (offline) DrawOfflineControls();
            else { DrawSessionControls(state); Voice.VoiceUi.DrawHostSettings(); }

            GUILayout.Space(10);
            DrawPlayers();
        }

        private static void DrawOfflineControls()
        {
            bool safe = PatchVerifier.MultiplayerSafe;

            // Name
            GUILayout.BeginHorizontal();
            GUILayout.Label("Name", UiStyle.Label, GUILayout.Width(110));
            _name = GUILayout.TextField(_name ?? "", 24, UiStyle.Field, GUILayout.Width(260));
            GUILayout.Label(string.IsNullOrEmpty(_name) ? "(empty = Steam name)" : "", UiStyle.Small);
            GUILayout.EndHorizontal();

            // Transport switch (config value; a command-line override wins and is shown)
            if (CtConfig.Transport != null)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label("Transport", UiStyle.Label, GUILayout.Width(110));
                foreach (TransportKind k in new[] { TransportKind.Steam, TransportKind.Local })
                {
                    bool sel = CtConfig.Transport.Value == k;
                    if (GUILayout.Button(sel ? "[" + k + "]" : k.ToString(), UiStyle.Button, GUILayout.Width(110)) && !sel)
                        CtConfig.Transport.Value = k;
                }
                if (CtConfig.EffectiveTransport != CtConfig.Transport.Value)
                    GUILayout.Label("(command line: " + CtConfig.EffectiveTransport + ")", UiStyle.Small);
                GUILayout.EndHorizontal();
            }

            GUILayout.Space(6);
            GUI.enabled = safe;
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("HOST", UiStyle.Button, GUILayout.Width(160), GUILayout.Height(32)))
            {
                SaveName();
                SessionControl.Host();
            }
            GUILayout.Label(IsSteam ? "Creates a Steam lobby (friends can join)." : "Listens on port " + (CtConfig.LocalPort != null ? CtConfig.EffectivePort : 27777) + ".", UiStyle.Small);
            GUILayout.EndHorizontal();

            GUILayout.Space(4);
            GUILayout.BeginHorizontal();
            if (IsSteam)
            {
                GUILayout.Label("Lobby / code", UiStyle.Label, GUILayout.Width(110));
                _steamCode = GUILayout.TextField(_steamCode ?? "", 40, UiStyle.Field, GUILayout.Width(260));
                if (GUILayout.Button("Paste", UiStyle.Button, GUILayout.Width(70))) _steamCode = UiStyle.Sanitize(GUIUtility.systemCopyBuffer, 40);
                if (GUILayout.Button("JOIN", UiStyle.Button, GUILayout.Width(90)) && !string.IsNullOrWhiteSpace(_steamCode))
                {
                    SaveName();
                    SessionControl.Join(_steamCode.Trim());
                }
            }
            else
            {
                GUILayout.Label("Address", UiStyle.Label, GUILayout.Width(110));
                _address = GUILayout.TextField(_address ?? "", 64, UiStyle.Field, GUILayout.Width(260));
                if (GUILayout.Button("Reset", UiStyle.Button, GUILayout.Width(70))) _address = DefaultAddress();
                if (GUILayout.Button("JOIN", UiStyle.Button, GUILayout.Width(90)))
                {
                    SaveName();
                    SessionControl.Join(string.IsNullOrWhiteSpace(_address) ? null : _address.Trim());
                }
            }
            GUILayout.EndHorizontal();
            if (IsSteam) GUILayout.Label("Or accept a Steam invite / use \"Join game\" on a friend in the Steam overlay.", UiStyle.Small);
            GUI.enabled = true;
        }

        private static void SaveName()
        {
            if (CtConfig.PlayerName == null) return;
            string n = UiStyle.Sanitize(_name, 24);
            if (n != CtConfig.PlayerName.Value) CtConfig.PlayerName.Value = n;
        }

        private static void DrawSessionControls(SessionState state)
        {
            string code = SessionControl.JoinCode;
            if (!string.IsNullOrEmpty(code))
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label("Join code", UiStyle.Label, GUILayout.Width(110));
                GUILayout.Label(code, UiStyle.Header);
                if (GUILayout.Button("Copy", UiStyle.Button, GUILayout.Width(70)))
                {
                    GUIUtility.systemCopyBuffer = code;
                    _copiedNote = "copied";
                    _copiedUntil = Time.unscaledTime + 2f;
                }
                if (Time.unscaledTime < _copiedUntil) GUILayout.Label(_copiedNote, UiStyle.Small);
                GUILayout.FlexibleSpace();
                GUILayout.EndHorizontal();
            }

            GUILayout.Space(4);
            GUILayout.BeginHorizontal();
            if (IsSteam && (state == SessionState.Hosting || state == SessionState.Connected))
                if (GUILayout.Button("INVITE FRIENDS", UiStyle.Button, GUILayout.Width(180), GUILayout.Height(32))) SessionControl.InviteFriends();
            GUI.enabled = state != SessionState.Disconnecting;
            string leave = state == SessionState.Hosting ? "STOP HOSTING" : state == SessionState.Connecting || state == SessionState.Starting ? "CANCEL" : "LEAVE";
            if (GUILayout.Button(leave, UiStyle.Button, GUILayout.Width(160), GUILayout.Height(32))) SessionControl.Leave();
            GUI.enabled = true;
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
        }

        private static void DrawPlayers()
        {
            GUILayout.Label($"PLAYERS ({(Net.Active ? Net.Peers.Count : 1)}/{GameRules.MaxPlayers})", UiStyle.Header);
            GUILayout.BeginHorizontal();
            GUILayout.Label("NAME", UiStyle.Small, GUILayout.Width(210));
            GUILayout.Label("ID", UiStyle.Small, GUILayout.Width(40));
            GUILayout.Label("RTT", UiStyle.Small, GUILayout.Width(70));
            GUILayout.Label("LOSS", UiStyle.Small, GUILayout.Width(60));
            GUILayout.Label("STATUS", UiStyle.Small, GUILayout.Width(90));
            GUILayout.EndHorizontal();

            _scroll = GUILayout.BeginScrollView(_scroll, GUILayout.Height(140));
            if (!Net.Active)
            {
                var local = PlayerRegistry.Local;
                GUILayout.BeginHorizontal();
                GUILayout.Label(UiStyle.Sanitize(CtConfig.EffectiveName, 20) is var n && n.Length > 0 ? n + " (you)" : "You", UiStyle.Label, GUILayout.Width(210));
                GUILayout.Label("-", UiStyle.Label, GUILayout.Width(40));
                GUILayout.Label("-", UiStyle.Label, GUILayout.Width(70));
                GUILayout.Label("-", UiStyle.Label, GUILayout.Width(60));
                GUILayout.Label(local == null ? "offline" : local.Alive ? "alive" : "dead", UiStyle.Label, GUILayout.Width(90));
                GUILayout.EndHorizontal();
            }
            else
            {
                foreach (var p in Net.Peers)
                {
                    var np = PlayerRegistry.Get(p.Id);
                    string status = !p.InGame ? "loading" : np == null ? "-" : np.Alive ? "alive" : "dead";
                    var statusColor = status == "dead" ? UiStyle.Bad : status == "alive" ? UiStyle.Good : UiStyle.Dim;
                    string name = UiStyle.Sanitize(p.Name, 20);
                    if (name.Length == 0) name = "Player " + p.Id;
                    GUILayout.BeginHorizontal();
                    UiStyle.ColorLabel(name + (p.IsHost ? " [H]" : "") + (p.IsLocal ? " (you)" : ""), p.IsLocal ? UiStyle.Accent : UiStyle.Text, UiStyle.Label, GUILayout.Width(210));
                    GUILayout.Label("#" + p.Id, UiStyle.Label, GUILayout.Width(40));
                    GUILayout.Label(p.IsLocal ? "-" : p.RttMs.ToString("0") + " ms", UiStyle.Label, GUILayout.Width(70));
                    GUILayout.Label(p.IsLocal ? "-" : (p.Loss * 100f).ToString("0.#") + "%", UiStyle.Label, GUILayout.Width(60));
                    UiStyle.ColorLabel(status, statusColor, UiStyle.Label, GUILayout.Width(90));
                    if (Net.IsHost && !p.IsLocal && GUILayout.Button("Kick", UiStyle.Button, GUILayout.Width(60)))
                        Net.Kick(p.Id, "Kicked by host");
                    // Host admin moves (Game/Players/AdminMoves; console ct_respawn / ct_tp / ct_tpto)
                    if (Net.IsHost && np != null && p.InGame)
                    {
                        if (!np.Alive && GUILayout.Button("Respawn", UiStyle.Button, GUILayout.Width(80)))
                            Toasts.Show(Game.Players.AdminMoves.HostMove(Game.Players.AdminMoves.KRespawn, new[] { p.Id }, Game.Players.AdminMoves.DefaultAnchor()));
                        if (!p.IsLocal && np.Alive && GUILayout.Button("Bring", UiStyle.Button, GUILayout.Width(64)))
                            Toasts.Show(Game.Players.AdminMoves.HostMove(Game.Players.AdminMoves.KTeleport, new[] { p.Id }, Net.LocalPeer));
                        if (!p.IsLocal && np.Alive && GUILayout.Button("Go to", UiStyle.Button, GUILayout.Width(64)))
                            Toasts.Show(Game.Players.AdminMoves.HostMove(Game.Players.AdminMoves.KTeleport, new[] { Net.LocalPeer }, p.Id));
                    }
                    GUILayout.EndHorizontal();
                }
            }
            GUILayout.EndScrollView();
        }

        internal static string StateText(SessionState s)
        {
            switch (s)
            {
                case SessionState.Offline: return "OFFLINE";
                case SessionState.Starting: return "STARTING...";
                case SessionState.Hosting: return "HOSTING";
                case SessionState.Connecting: return "CONNECTING...";
                case SessionState.Connected: return "CONNECTED";
                case SessionState.Disconnecting: return "DISCONNECTING...";
                default: return s.ToString().ToUpperInvariant();
            }
        }

        private static Color StateColor(SessionState s) =>
            s == SessionState.Hosting || s == SessionState.Connected ? UiStyle.Good
            : s == SessionState.Offline ? UiStyle.Dim : UiStyle.Accent;
    }
}
