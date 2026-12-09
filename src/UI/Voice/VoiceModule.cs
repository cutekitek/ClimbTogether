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
            try { VoiceConfig.Bind(); }
            catch (Exception e) { CtLog.Warn("[Voice] config bind failed, using defaults: " + e.Message); }
            VoiceChat.Init();
            Diagnostics.Register("Voice", () => Net.Active ? VoiceChat.Describe() : "offline");
        }

        public override void Update()
        {
            VoiceSettingsPage.Update();
#if CT_DEV
            VoiceMixProbe.Update();
#endif
            VoiceChat.Update();
            VoiceLobbyRow.Update();
        }

        private static bool _hudFailed;

        public override void LateUpdate()
        {
            VoiceChat.LateUpdate();
            try { VoiceUi.LateUpdate(); }
            catch (Exception e) { if (!_hudFailed) CtLog.Warn("[Voice] hud: " + e); _hudFailed = true; }
        }

        public override void OnSceneLoaded(string sceneName) => VoiceSettingsPage.RequestScan(3);
        public override void OnSessionStarted() => VoiceChat.SessionStarted();
        public override void OnSessionEnded(string reason) { VoiceChat.SessionEnded(); VoiceLobbyRow.Remove(); VoiceUi.ForceShow = false; }
        public override void OnPeerJoined(NetPeerInfo peer) => VoiceChat.PeerJoined(peer);
        public override void OnPeerLeft(NetPeerInfo peer) => VoiceChat.PeerLeft(peer);
    }
}
