using System;
using ClimbTogether.Networking;

namespace ClimbTogether.UI.Voice
{
    /// <summary>
    /// Proximity voice chat module (<see cref="VoiceChat"/>: capture, routing, playback; <see cref="VoiceUi"/>: pause-menu
    /// player list, indicators, F7 host settings; <see cref="VoiceLobbyRow"/>: the lobby toggle; <see cref="VoiceSettingsPage"/>:
    /// microphone rows in the vanilla Settings → Audio tab (gain, device, level meter + threshold, mic test); dev actions in
    /// <see cref="VoiceDev"/>). Messages UiBase+8..+12 (Net/Pure/VoiceModel.cs). Nothing runs outside a session, except the
    /// settings page's mic test.
    /// </summary>
    public sealed class VoiceModule : CtModule
    {
        public override string Name => "Voice";
        public override int Order => 105;

        public override void Init()
        {
            try { VoiceConfig.Bind(Plugin.Instance != null ? Plugin.Instance.Config : null); }
            catch (Exception e) { CtLog.Warn("[Voice] config bind failed, using defaults: " + e.Message); }
            VoiceChat.Init();
            NetOverlay.RegisterDebugSection("Voice", () => Net.Active ? VoiceChat.Describe() : "offline");
        }

        public override void Update()
        {
            VoiceSettingsPage.Update();
            VoiceMixProbe.Update();
            VoiceChat.Update();
            VoiceLobbyRow.Update();
        }

        public override void LateUpdate() => VoiceChat.LateUpdate();

        public override void OnGUI()
        {
            if (!Net.Active) return;
            UiStyle.Begin();
            try { VoiceUi.Draw(); }
            finally { UiStyle.End(); }
        }

        public override void OnSessionStarted() => VoiceChat.SessionStarted();
        public override void OnSessionEnded(string reason) { VoiceChat.SessionEnded(); VoiceLobbyRow.Remove(); VoiceUi.ForceShow = false; }
        public override void OnPeerJoined(NetPeerInfo peer) => VoiceChat.PeerJoined(peer);
        public override void OnPeerLeft(NetPeerInfo peer) => VoiceChat.PeerLeft(peer);
    }
}
