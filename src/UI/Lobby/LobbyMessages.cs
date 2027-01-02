using System;
using System.Collections.Generic;
using ClimbTogether.Networking;

namespace ClimbTogether.UI.Lobby
{
    [NetMessage(MsgIds.UiBase + 2, HostOnly = true, RateLimit = 20)]
    public struct LobbyStateMsg : INetMessage
    {
        public LobbyState State;
        public void Write(BitWriter w) => (State ?? new LobbyState()).Write(w);
        public void Read(BitReader r) => State = LobbyState.Read(r);
    }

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

    [NetMessage(MsgIds.UiBase + 7, HostOnly = true, RateLimit = 10)]
    public struct LobbyRefusedMsg : INetMessage
    {
        public string Reason;
        public void Write(BitWriter w) => w.WriteString(Reason ?? "", 200);
        public void Read(BitReader r) => Reason = r.ReadString(200);
    }
}
