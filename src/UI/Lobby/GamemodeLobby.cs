using ClimbTogether.Networking;

namespace ClimbTogether.UI.Lobby
{
    /// <summary>
    /// Gamemode lobby: when the host opens a gamemode's setup page (Settings, Trinkets &amp; Bindings, PLAY / BACK),
    /// every client in the main menu opens the same page. World settings and host-only bindings are the host's
    /// (read-only on clients, live); each player picks their own trinkets and per-player bindings, which apply only
    /// to them. Clients' PLAY is READY; the host's PLAY starts once everyone is ready (or on a second press).
    /// Host: <see cref="LobbyHost"/>; client: <see cref="LobbyClient"/>; UI: <see cref="LobbyView"/>; patches:
    /// LobbyPatches.cs; classification: <see cref="LoadoutRules"/>. Messages UiBase+2 / +3.
    /// </summary>
    public sealed class LobbyModule : CtModule
    {
        public override string Name => "Lobby";
        public override int Order => 110;

        public override void Init()
        {
            Net.On<LobbyStateMsg>(LobbyClient.OnState);
            Net.On<LobbyReadyMsg>(LobbyHost.OnReady);
        }

        public override void Update()
        {
            if (!Net.Active) { LobbyView.Restore(); return; }
            LobbyHost.Update();
            LobbyClient.Update();
            LobbyView.Update();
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
