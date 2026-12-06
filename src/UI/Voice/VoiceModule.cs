using System;
using ClimbTogether.Networking;

namespace ClimbTogether.UI.Voice
{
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
