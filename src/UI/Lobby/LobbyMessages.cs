using System;
using System.Collections.Generic;
using ClimbTogether.Networking;

namespace ClimbTogether.UI.Lobby
{
    /// <summary>
    /// Host → clients: the lobby snapshot (host's gamemode screen, world settings, host-only bindings, roster).
    /// Sent on every change, to a joining peer, and while in a run (Screen None) so a late joiner still learns the
    /// host-only bindings of the run.
    /// </summary>
    [NetMessage(MsgIds.UiBase + 2, HostOnly = true, RateLimit = 20)]
    public struct LobbyStateMsg : INetMessage
    {
        public LobbyState State;
        public void Write(BitWriter w) => (State ?? new LobbyState()).Write(w);
        public void Read(BitReader r) => State = LobbyState.Read(r);
    }

    /// <summary>
    /// Client → host: presence on the setup screen and READY with the client's own loadout (trinkets + per-player
    /// bindings, asset names). Sent on every change. The host validates everything.
    /// </summary>
    [NetMessage(MsgIds.UiBase + 3, RateLimit = 10)]
    public struct LobbyReadyMsg : INetMessage
    {
        public uint Epoch, SettingsRev;
        public bool Ready, InScreen;
        public string ModeAsset;
        public List<string> Loadout;

        public void Write(BitWriter w)
        {
            w.WriteVarUInt(Epoch); w.WriteVarUInt(SettingsRev);
            w.WriteBool(Ready); w.WriteBool(InScreen);
            w.WriteString(ModeAsset ?? "", LobbyState.MaxName);
            LobbyState.WriteList(w, Loadout);
        }

        public void Read(BitReader r)
        {
            Epoch = r.ReadVarUInt(); SettingsRev = r.ReadVarUInt();
            Ready = r.ReadBool(); InScreen = r.ReadBool();
            ModeAsset = r.ReadString(LobbyState.MaxName);
            Loadout = LobbyState.ReadList(r);
        }
    }
}
