using System;
using HarmonyLib;
using Steamworks;

namespace ClimbTogether.Networking.Transport
{
    /// <summary>
    /// Steam rich presence for the co-op session: "connect" (so friends get "Join game"), and the
    /// steam_player_group keys (party display). The game's <c>SteamManager.UpdateRichPresence</c> calls
    /// <c>SteamFriends.ClearRichPresence()</c> whenever its own presence version changes, wiping these keys,
    /// so <see cref="SteamRichPresencePatch"/> re-applies them in a postfix.
    /// </summary>
    public static class SteamPresence
    {
        internal static ulong HostSteamId, LobbyId;
        internal static int GroupSize;
        internal static bool Dirty;

        /// <summary>Connect string friends' clients will receive ("+connect_lobby id", or the host SteamID64).</summary>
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

    /// <summary>
    /// Postfix on the game's private <c>SteamManager.UpdateRichPresence()</c> (runs every frame from
    /// <c>SteamManager.Update</c>; it only touches Steam when <c>lastRichPresenceVersion</c> changes).
    /// Falls through untouched in single player: nothing is set unless a session published presence.
    /// </summary>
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
            bool wiped = v != _seenVersion; // the original just ran ClearRichPresence()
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
