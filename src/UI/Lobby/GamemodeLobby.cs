using ClimbTogether.Networking;

namespace ClimbTogether.UI.Lobby
{
    public sealed class LobbyModule : CtModule
    {
        public override string Name => "Lobby";
        public override int Order => 110;

        public override void Init()
        {
            Net.On<LobbyStateMsg>(LobbyClient.OnState);
            Net.On<LobbyReadyMsg>(LobbyHost.OnReady);
            Net.On<LobbyRefusedMsg>(LobbyClient.OnRefused);
        }

        public override void Update()
        {
            if (!Net.Active) { LobbyView.Restore(); SettingRows.Unlock(); RunConfigTab.Tick(); return; }
            LobbyHost.Update();
            LobbyClient.Update();
            LobbyView.Update();
            RunConfigTab.Tick();
        }

        public override void OnSceneLoaded(string sceneName)
        {
            if (Net.IsClient) LobbyClient.SceneLoaded(sceneName);
        }

        public override void OnSessionStarted() { LobbyHost.Reset(); LobbyClient.Reset(); }

        public override void OnSessionEnded(string reason)
        {
            LobbyHost.Reset();
            LobbyClient.Reset();
            LobbyView.Restore();
            SettingRows.Unlock();
        }

        public override void OnPeerJoined(NetPeerInfo peer) => LobbyHost.PeerJoined(peer);
        public override void OnPeerLeft(NetPeerInfo peer) => LobbyHost.PeerLeft(peer);
    }

    internal static class GamemodeLobby
    {
        internal static string Describe() =>
            !Net.Active ? "offline" : Net.IsHost ? LobbyHost.Describe() : LobbyClient.Describe();
    }
}
