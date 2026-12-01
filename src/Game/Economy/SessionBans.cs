using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using ClimbTogether.Networking;
using ClimbTogether.UI;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Economy
{
    /// <summary>
    /// Content that does not work in multiplayer is never offered or granted while a session is active (single player
    /// stays vanilla: every patch falls through when <c>!Net.Active</c>).
    /// <list type="bullet">
    /// <item><b>Calming Buddy</b>: trinket <c>Trinket_CalmingBuddy</c>, which grants the perk
    ///   <c>Perk_Trinket_CalmingBuddy</c> (buff <c>slowTimeInventory</c>: <c>Time.timeScale</c> drops while the bag is
    ///   open, CL_GameManager.RefreshTimescale).</item>
    /// <item><b>Neurotech Advertising: CHILL OUT</b>: the "CHILL OUT" pop-up ad (<c>ENV_PopupAd_Template</c>
    ///   <c>Perk_Neurotech_Chill</c>, buff <c>BuffContainer_Perk_Neurotech_Slow</c>, a slow-time buff) of the perk
    ///   Neurotech Advertising (<c>Perk_NeurotechAds</c>, module PerkModule_PopupAds). The perk itself and its three other
    ///   ads (HANGING TIGHT?, GREAT DEALS, NEED GRIP?) stay; a whole perk can be banned with
    ///   <c>[Economy] SessionBannedPerks</c>.</item>
    /// </list>
    /// Both slow <c>Time.timeScale</c> on one machine, which a networked session cannot follow.
    /// Sources covered: the lobby trinket picker (hidden), run start (dropped from the loadout read by
    /// StartFreshGamemode, so neither the trinket nor its score multiplier applies; Trinket.Activate also refuses it),
    /// perk computers / random perk commands (Perk.CanSpawn = false), every perk grant (ENT_Player.AddPerk refused:
    /// perk givers, items, altars, trades, perk combiners, console) and the ad pool (ENV_PopupAd.Initialize).
    /// Already owned when a session is active: a banned perk is removed from the local player (1 Hz check) and an active
    /// banned ad buff is removed; the saved single-player loadout is not rewritten (it just does not apply in a session).
    /// </summary>
    internal static class SessionBans
    {
        private static ConfigEntry<string> _trinkets, _perks, _ads;
        private static HashSet<string> _bTrinkets = new HashSet<string>(), _bPerks = new HashSet<string>(), _bAds = new HashSet<string>();
        private static List<string> _adBuffIds;
        private static float _nextTick;
        public static int RefusedGrants, HiddenTrinkets, DroppedFromLoadout, RemovedPerks, FilteredAds, RemovedAdBuffs;

        public static void Bind(ConfigFile cfg)
        {
            _trinkets = cfg.Bind("Economy", "SessionBannedTrinkets", "Trinket_CalmingBuddy",
                "Trinkets (asset names, comma separated) not offered or applied in multiplayer sessions. Calming Buddy slows time locally.");
            _perks = cfg.Bind("Economy", "SessionBannedPerks", "Perk_Trinket_CalmingBuddy",
                "Perks (ids, comma separated) never offered or granted in multiplayer sessions.");
            _ads = cfg.Bind("Economy", "SessionBannedAds", "Perk_Neurotech_Chill",
                "Neurotech Advertising pop-up ads (asset names, comma separated) that never appear in multiplayer sessions. Perk_Neurotech_Chill = CHILL OUT (slows time).");
            Parse();
            _trinkets.SettingChanged += (s, e) => Parse();
            _perks.SettingChanged += (s, e) => Parse();
            _ads.SettingChanged += (s, e) => Parse();
        }

        private static void Parse()
        {
            HashSet<string> Split(ConfigEntry<string> c) => new HashSet<string>(
                (c?.Value ?? "").Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).Where(x => x.Length > 0),
                StringComparer.OrdinalIgnoreCase);
            _bTrinkets = Split(_trinkets); _bPerks = Split(_perks); _bAds = Split(_ads);
            _adBuffIds = null;
        }

        public static bool IsBannedPerk(Perk p) => Net.Active && p != null && (_bPerks.Contains(p.id ?? "") || _bPerks.Contains(p.name ?? ""));
        public static bool IsBannedPerkId(string id) => Net.Active && !string.IsNullOrEmpty(id) && _bPerks.Contains(id);
        public static bool IsBannedTrinket(Trinket t) => Net.Active && t != null && (_bTrinkets.Contains(t.name ?? "") || _bTrinkets.Contains(t.title ?? ""));
        public static bool IsBannedTrinketName(string n) => Net.Active && !string.IsNullOrEmpty(n) && _bTrinkets.Contains(n);
        public static bool IsBannedAd(ENV_PopupAd_Template a) => Net.Active && a != null && (_bAds.Contains(a.name ?? "") || _bAds.Contains(a.description ?? ""));

        internal static void NoteRefused(string what)
        {
            RefusedGrants++;
            CtLog.Info($"[Economy] {what} is disabled in multiplayer: not granted");
        }

        /// <summary>Session, 1 Hz: banned perks / active banned ad buffs on the local player are removed.</summary>
        public static void Tick()
        {
            if (Time.unscaledTime < _nextTick) return;
            _nextTick = Time.unscaledTime + 1f;
            var p = ENT_Player.GetPlayer();
            if (p == null || p.perks == null) return;
            try
            {
                foreach (var perk in p.perks.ToList())
                {
                    if (perk == null || !IsBannedPerk(perk)) continue;
                    p.RemovePerk(perk.id);
                    RemovedPerks++;
                    CtLog.Info($"[Economy] removed {perk.id} ({perk.title}) from the local player: disabled in multiplayer");
                    Toasts.Show($"{perk.title} is disabled in multiplayer");
                }
                if (p.curBuffs != null)
                    foreach (var id in AdBuffIds())
                        if (p.curBuffs.HasBuffContainer(id))
                        {
                            p.curBuffs.RemoveBuffContainer(id);
                            RemovedAdBuffs++;
                            CtLog.Info($"[Economy] removed the active ad buff {id}: disabled in multiplayer");
                        }
            }
            catch (Exception e) { CtLog.Debug("[Economy] bans tick: " + e.Message); }
        }

        /// <summary>Buff container ids of the banned ads (from the Neurotech ad prefabs of the perk database).</summary>
        private static List<string> AdBuffIds()
        {
            if (_adBuffIds != null) return _adBuffIds;
            var ids = new List<string>();
            var db = CL_AssetManager.GetFullCombinedAssetDatabase();
            if (db?.perkAssets == null) return ids;
            foreach (var perk in db.perkAssets)
            {
                if (perk?.modules == null) continue;
                foreach (var m in perk.modules)
                {
                    var ad = m is PerkModule_PopupAds pa && pa.tempPrefab != null ? pa.tempPrefab.GetComponent<ENV_PopupAd>() : null;
                    if (ad?.ads == null) continue;
                    foreach (var t in ad.ads)
                    {
                        string id = t != null && (_bAds.Contains(t.name ?? "") || _bAds.Contains(t.description ?? "")) ? t.buffContainer?.buffContainer?.id : null;
                        if (!string.IsNullOrEmpty(id) && !ids.Contains(id)) ids.Add(id);
                    }
                }
            }
            return _adBuffIds = ids;
        }

        internal static List<string> FilterLoadout(List<string> names)
        {
            if (names == null || !Net.Active || !names.Any(IsBannedTrinketName)) return names;
            var kept = names.Where(n => !IsBannedTrinketName(n)).ToList();
            DroppedFromLoadout += names.Count - kept.Count;
            CtLog.Info($"[Economy] run start: {string.Join(",", names.Where(IsBannedTrinketName))} dropped from the loadout (disabled in multiplayer)");
            return kept;
        }

        public static string Describe()
            => $"bans trinkets [{string.Join(",", _bTrinkets)}] perks [{string.Join(",", _bPerks)}] ads [{string.Join(",", _bAds)}] refused={RefusedGrants} hidden={HiddenTrinkets} dropped={DroppedFromLoadout} removed={RemovedPerks} ads={FilteredAds}/{RemovedAdBuffs}";
    }

    // ======================= patches =======================

    [HarmonyPatch(typeof(Perk), nameof(Perk.CanSpawn))]
    internal static class Patch_Perk_CanSpawn_SessionBans
    {
        private static void Postfix(Perk __instance, ref bool __result)
        {
            if (__result && SessionBans.IsBannedPerk(__instance)) __result = false;
        }
    }

    [HarmonyPatch(typeof(ENT_Player), nameof(ENT_Player.AddPerk))]
    internal static class Patch_ENT_Player_AddPerk_SessionBans
    {
        [HarmonyPriority(Priority.First)]
        private static bool Prefix(Perk perk, ref Perk __result)
        {
            if (!SessionBans.IsBannedPerk(perk)) return true;
            SessionBans.NoteRefused($"perk {perk.id} ({perk.title})");
            __result = null;
            return false;
        }
    }

    [HarmonyPatch(typeof(Trinket), nameof(Trinket.Activate))]
    internal static class Patch_Trinket_Activate_SessionBans
    {
        private static bool Prefix(Trinket __instance)
        {
            if (!SessionBans.IsBannedTrinket(__instance)) return true;
            SessionBans.NoteRefused($"trinket {__instance.name} ({__instance.title})");
            return false;
        }
    }

    [HarmonyPatch(typeof(ENV_PopupAd), nameof(ENV_PopupAd.Initialize))]
    internal static class Patch_ENV_PopupAd_Initialize_SessionBans
    {
        private static readonly AccessTools.FieldRef<ENV_PopupAd, bool> Initialized = AccessTools.FieldRefAccess<ENV_PopupAd, bool>("initialized");

        private static bool Prefix(ENV_PopupAd __instance)
        {
            if (!Net.Active || __instance == null || __instance.ads == null || Initialized(__instance)) return true;
            if (!__instance.ads.Any(SessionBans.IsBannedAd)) return true;
            var kept = __instance.ads.Where(a => a != null && !SessionBans.IsBannedAd(a)).ToList();
            SessionBans.FilteredAds++;
            if (kept.Count == 0) { __instance.Close(); return false; }
            __instance.ads = kept;   // this ad instance only (the prefab keeps its list)
            return true;
        }
    }

    /// <summary>Lobby: banned trinkets get no icon in the picker while a session is active.</summary>
    [HarmonyPatch(typeof(UI_TrinketPicker), nameof(UI_TrinketPicker.ReloadTrinkets))]
    internal static class Patch_TrinketPicker_ReloadTrinkets_SessionBans
    {
        private static readonly AccessTools.FieldRef<UI_TrinketPicker, M_Gamemode> Mode = AccessTools.FieldRefAccess<UI_TrinketPicker, M_Gamemode>("currentGamemode");

        private static void Prefix(UI_TrinketPicker __instance, out List<Trinket> __state)
        {
            __state = null;
            if (!Net.Active) return;
            var list = Mode(__instance)?.availableTrinkets;
            if (list?.trinkets == null || !list.trinkets.Any(SessionBans.IsBannedTrinket)) return;
            __state = list.trinkets;
            list.trinkets = list.trinkets.Where(t => !SessionBans.IsBannedTrinket(t)).ToList();
            SessionBans.HiddenTrinkets++;
        }

        private static Exception Finalizer(UI_TrinketPicker __instance, List<Trinket> __state, Exception __exception)
        {
            if (__state != null)
            {
                var list = Mode(__instance)?.availableTrinkets;
                if (list != null) list.trinkets = __state;   // the shared asset keeps its full list
            }
            return __exception;
        }
    }

    /// <summary>Run start: the loadout StartFreshGamemode reads loses banned trinkets (no activation, no score bonus).</summary>
    [HarmonyPatch(typeof(M_Gamemode), nameof(M_Gamemode.StartFreshGamemode))]
    internal static class Patch_M_Gamemode_StartFreshGamemode_SessionBans
    {
        internal static bool InStart;
        private static void Prefix() => InStart = Net.Active;
        private static void Finalizer() => InStart = false;
    }

    [HarmonyPatch(typeof(StatManager.SaveData), nameof(StatManager.SaveData.GetGamemodeTrinkets))]
    internal static class Patch_SaveData_GetGamemodeTrinkets_SessionBans
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ref List<string> __result)
        {
            if (!Patch_M_Gamemode_StartFreshGamemode_SessionBans.InStart) return;
            __result = SessionBans.FilterLoadout(__result);   // a copy: the saved list is not changed
        }
    }
}
