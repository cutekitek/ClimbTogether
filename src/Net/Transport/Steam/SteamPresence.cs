using System;
using HarmonyLib;
using Steamworks;

namespace ClimbTogether.Networking.Transport
{
    public static class SteamPresence
    {
        internal static ulong HostSteamId, LobbyId;
        internal static int GroupSize;
        internal static bool Dirty;

        public static string ConnectString =>
            LobbyId != 0 ? "+connect_lobby " + LobbyId : HostSteamId != 0 ? "+connect_lobby " + HostSteamId : null;

        public static void Set(ulong hostSteamId, ulong lobbyId)
        {
            HostSteamId = hostSteamId; LobbyId = lobbyId; Dirty = true;
        }

        public static void SetGroupSize(int n)
        {
            if (n != GroupSize) { GroupSize = n; Dirty = true; }
        }

        public static void Clear()
        {
            if (HostSteamId == 0 && LobbyId == 0) return;
            HostSteamId = 0; LobbyId = 0; GroupSize = 0; Dirty = true;
        }
    }

    [HarmonyPatch(typeof(SteamManager), "UpdateRichPresence")]
    internal static class SteamRichPresencePatch
    {
        private static readonly AccessTools.FieldRef<SteamManager, int> VersionRef =
            AccessTools.FieldRefAccess<SteamManager, int>("lastRichPresenceVersion");
        private static int _seenVersion = int.MinValue;
        private static bool _applied;

        private static void Postfix(SteamManager __instance)
        {
            if (!SteamManager.connected) return;
            int v = VersionRef(__instance);
            bool wiped = v != _seenVersion;
            _seenVersion = v;
            if (!SteamPresence.Dirty && !(wiped && _applied)) return;
            SteamPresence.Dirty = false;
            try
            {
                string connect = SteamPresence.ConnectString;
                if (connect == null)
                {
                    if (_applied && !wiped)
                    {
                        SteamFriends.SetRichPresence("connect", "");
                        SteamFriends.SetRichPresence("steam_player_group", "");
                        SteamFriends.SetRichPresence("steam_player_group_size", "");
                    }
                    _applied = false;
                    return;
                }
                SteamFriends.SetRichPresence("connect", connect);
                ulong group = SteamPresence.LobbyId != 0 ? SteamPresence.LobbyId : SteamPresence.HostSteamId;
                SteamFriends.SetRichPresence("steam_player_group", group.ToString());
                SteamFriends.SetRichPresence("steam_player_group_size", Math.Max(1, SteamPresence.GroupSize).ToString());
                _applied = true;
            }
            catch (Exception e) { CtLog.Warn("Rich presence: " + e.Message); }
        }
    }
}
