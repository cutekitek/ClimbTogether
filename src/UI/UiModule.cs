using System;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.UI
{
    public sealed class UiModule : CtModule
    {
        public override string Name => "UI";
        public override int Order => 100;

        private SessionState _lastState = SessionState.Offline;
        private string _lastError;

        public override void Init()
        {
            Notices.ToastSink = (text, kind) => { if (kind == NoticeKind.Error) Toasts.Error(text); else Toasts.Show(text, kind == NoticeKind.Alert ? ToastKind.Alert : ToastKind.Info); };
            Notices.ChatSink = ChatFeed.System;
            Notices.BroadcastSink = ChatFeed.BroadcastSystem;
            Notices.HotkeyDownSink = KeyBinds.Down;
            Notices.HotkeysBlockedSink = () => UiInput.Capturing || KeyBinds.BlocksHotkeys;

            try { UiConfig.Bind(Plugin.Instance != null ? Plugin.Instance.Config : null); }
            catch (Exception e) { CtLog.Warn("[UI] config bind failed, using defaults: " + e.Message); }

            ChatFeed.Init();
            Pings.Init();
            DeathNotices.Init();
            NetOverlay.Visible = CtConfig.ShowNetOverlay != null && CtConfig.ShowNetOverlay.Value;
            MenuInjector.OnClicked = fromPause => MultiplayerMenu.Open();
            MultiplayerMenu.RegisterTab("keys", "KEY BINDINGS", KeyBindsTab.Draw);
            Game.Players.SpectateKeys.Ensure();
            SessionControl.StateChanged += OnStateChanged;

            if (!PatchVerifier.MultiplayerSafe)
                Toasts.Error($"ClimbTogether: multiplayer disabled, {PatchVerifier.FailedCritical.Count} critical patch(es) failed");
        }

        public override void Update()
        {
            try { KeyBinds.Update(); } catch (Exception e) { CtLog.Debug("[UI] key capture: " + e.Message); }
            HandleHotkeys();
            try { Pings.Update(); } catch (Exception e) { CtLog.Debug("[UI] pings: " + e.Message); }
            UiInput.Tick();
            try { MenuInjector.Update(); } catch (Exception e) { CtLog.Debug("[UI] injector: " + e.Message); }
            NetOverlay.Update();

            string err = SessionControl.LastError;
            if (err != _lastError)
            {
                _lastError = err;
                if (!string.IsNullOrEmpty(err)) Toasts.Error(err);
            }
        }

        private static void HandleHotkeys()
        {
            if (ChatFeed.IsTyping) return;
            if (KeyBinds.BlocksHotkeys) return;
            bool gameText = UiInput.GameTextInputActive();

            var menuKey = CtConfig.MenuKey != null ? CtConfig.MenuKey.Value : KeyCode.F7;
            if (!gameText && menuKey != KeyCode.None && KeyBinds.Down(menuKey)) { MultiplayerMenu.Toggle(); LogKey("menu", menuKey, MultiplayerMenu.IsOpen ? "opened" : "closed"); }
            else if (MultiplayerMenu.IsOpen && Input.GetKeyDown(KeyCode.Escape)) MultiplayerMenu.Close();

            var overlayKey = UiConfig.OverlayKeyValue;
            if (!gameText && overlayKey != KeyCode.None && KeyBinds.Down(overlayKey)) { NetOverlay.Visible = !NetOverlay.Visible; LogKey("overlay", overlayKey, NetOverlay.Visible ? "shown" : "hidden"); }

            var chatKey = UiConfig.ChatKeyValue;
            if (!gameText && !MultiplayerMenu.IsOpen && Net.Active && chatKey != KeyCode.None && KeyBinds.Down(chatKey))
            { ChatFeed.OpenInput(); LogKey("chat", chatKey, "input opened"); }
        }

        private static void LogKey(string action, KeyCode key, string what) => CtLog.Info($"[Keys] {action} key {KeyBinds.Name(key)}: {what}");

        public override void OnGUI()
        {
            UiStyle.Begin();
            try
            {
                try { Pings.Draw(); } catch (Exception e) { CtLog.Debug("[UI] ping draw: " + e.Message); }
                NetOverlay.Draw();
                ChatFeed.Draw();
                Toasts.Draw();
                MultiplayerMenu.Draw();
            }
            finally { UiStyle.End(); }
        }

        public override void OnSceneLoaded(string sceneName)
        {
            MenuInjector.OnSceneLoaded();
            Pings.Clear();
        }

        private void OnStateChanged(SessionState s)
        {
            var prev = _lastState;
            _lastState = s;
            switch (s)
            {
                case SessionState.Hosting:
                    string code = SessionControl.JoinCode;
                    Toasts.Show(string.IsNullOrEmpty(code) ? "Hosting" : "Hosting. Join code: " + code, ToastKind.Success);
                    break;
                case SessionState.Connecting:
                    Toasts.Show("Connecting...");
                    break;
                case SessionState.Connected:
                    Toasts.Show("Connected to host", ToastKind.Success);
                    break;
                case SessionState.Offline:
                    if (prev != SessionState.Offline) Toasts.Show("Offline");
                    ChatFeed.CloseInput();
                    break;
            }
        }

        public override void OnSessionStarted() => ChatFeed.System("Session started");

        public override void OnSessionEnded(string reason)
        {
            ChatFeed.CloseInput();
            Pings.Clear();
            string r = UiStyle.Sanitize(reason, 160);
            ChatFeed.System(r.Length > 0 ? "Session ended: " + r : "Session ended");
            if (r.Length > 0) Toasts.Show("Session ended: " + r);
        }

        public override void OnPeerJoined(NetPeerInfo peer)
        {
            if (peer == null || peer.IsLocal) return;
            string n = PeerName(peer);
            ChatFeed.System(n + " joined");
            Toasts.Show(n + " joined", ToastKind.Success);
        }

        public override void OnPeerLeft(NetPeerInfo peer)
        {
            if (peer == null || peer.IsLocal) return;
            Pings.ForgetPeer(peer.Id);
            string n = PeerName(peer);
            ChatFeed.System(n + " left");
            Toasts.Show(n + " left");
        }

        private static string PeerName(NetPeerInfo p)
        {
            string n = UiStyle.Sanitize(p.Name, 24);
            return n.Length > 0 ? n : "Player " + p.Id;
        }
    }
}
