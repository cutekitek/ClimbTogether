using System;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.UI
{
    /// <summary>
    /// UI workstream entry point: multiplayer menu, menu-button injection, chat, toasts and the net overlay.
    /// Everything here works offline and touches no game state while closed (except drawing chat/toasts).
    /// </summary>
    public sealed class UiModule : CtModule
    {
        public override string Name => "UI";
        public override int Order => 100;

        private SessionState _lastState = SessionState.Offline;
        private string _lastError;

        public override void Init()
        {
            try { UiConfig.Bind(Plugin.Instance != null ? Plugin.Instance.Config : null); }
            catch (Exception e) { CtLog.Warn("[UI] config bind failed, using defaults: " + e.Message); }

            ChatFeed.Init();
            Pings.Init();
            DeathNotices.Init();
            NetOverlay.Visible = CtConfig.ShowNetOverlay != null && CtConfig.ShowNetOverlay.Value;
            MenuInjector.OnClicked = fromPause => MultiplayerMenu.Open();
            SessionControl.StateChanged += OnStateChanged;

            if (!PatchVerifier.MultiplayerSafe)
                Toasts.Error($"ClimbTogether: multiplayer disabled, {PatchVerifier.FailedCritical.Count} critical patch(es) failed");
        }

        public override void Update()
        {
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
            if (ChatFeed.IsTyping) return; // the chat field owns the keyboard (Enter/Esc handled there)
            bool gameText = UiInput.GameTextInputActive();

            var menuKey = CtConfig.MenuKey != null ? CtConfig.MenuKey.Value : KeyCode.F7;
            if (!gameText && menuKey != KeyCode.None && Input.GetKeyDown(menuKey)) MultiplayerMenu.Toggle();
            else if (MultiplayerMenu.IsOpen && Input.GetKeyDown(KeyCode.Escape)) MultiplayerMenu.Close();

            var overlayKey = UiConfig.OverlayKeyValue;
            if (!gameText && overlayKey != KeyCode.None && Input.GetKeyDown(overlayKey)) NetOverlay.Visible = !NetOverlay.Visible;

            var chatKey = UiConfig.ChatKeyValue;
            if (!gameText && !MultiplayerMenu.IsOpen && Net.Active && chatKey != KeyCode.None && Input.GetKeyDown(chatKey))
                ChatFeed.OpenInput();
        }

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
