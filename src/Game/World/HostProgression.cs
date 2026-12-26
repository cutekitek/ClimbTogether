using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.World
{
    internal static class HostProgression
    {
        public static int UpgradesSent, UpgradesApplied, PurchasesBlocked, UnlockFlagsKept;
        private static int _logs;

        internal static void Init() => Net.On<HostFacilitiesMsg>(OnFacilities);

        internal static SessionConfig Client =>
            Net.IsClient && !NetScene.InMenu && RunLifecycle.ClientFollowing ? RunLifecycle.ClientConfig : null;

        internal static string FacilityKey(string facility, string upgrade) => (facility ?? "") + "|" + (upgrade ?? "");

        internal static string StatKey(Item item) => item == null ? null : (item.statUnlockName ?? "") + "|" + item.statUnlockAmount;

        internal static void CaptureFacilities(List<string> into)
        {
            var facilities = StatManager.saveData?.facilities;
            if (facilities == null) return;
            foreach (var f in facilities)
            {
                if (f?.upgrades == null) continue;
                foreach (var u in f.upgrades)
                    if (u != null && u.owned && !string.IsNullOrEmpty(u.id)) into.Add(FacilityKey(f.id, u.id));
            }
        }

        internal static void CaptureStatUnlocks(List<string> into)
        {
            WKAssetDatabase db;
            try { db = CL_AssetManager.GetFullCombinedAssetDatabase(); }
            catch (Exception e) { CtLog.Warn("[World] item unlock capture skipped: " + e.Message); return; }
            if (db?.itemPrefabs == null) return;
            var seen = new HashSet<string>();
            foreach (var go in db.itemPrefabs)
            {
                var item = go != null ? go.GetComponent<Item_Object>()?.itemData : null;
                if (item == null || item.unlockType != Item.UnlockType.stat) continue;
                var key = StatKey(item);
                if (!seen.Add(key)) continue;
                try { if (item.IsUnlocked()) into.Add(key); }
                catch (Exception e) { CtLog.Debug($"[World] item unlock check for {go.name} failed: {e.Message}"); }
            }
        }

        internal static void HostPurchased(FacilityUpgrade upgrade, string facility)
        {
            if (!Net.IsHost || CL_GameManager.gMan == null || !RunLifecycle.HostRunActive) return;
            var list = new List<string>();
            CaptureFacilities(list);
            RunLifecycle.HostConfig?.SetFacilityUpgrades(new List<string>(list));
            UpgradesSent++;
            CtLog.Info($"[World] host bought facility upgrade {upgrade?.id} ({facility}); sending {list.Count} owned upgrades to clients");
            Net.Send(new HostFacilitiesMsg { RunId = RunLifecycle.HostConfig?.RunId ?? 0, Upgrades = list }, Target.Others);
        }

        private static void OnFacilities(HostFacilitiesMsg m, MessageContext ctx)
        {
            var cfg = RunLifecycle.ClientConfig;
            if (!Net.IsClient || !ctx.FromHost || cfg == null || m.RunId != cfg.RunId) return;
            cfg.SetFacilityUpgrades(m.Upgrades);
            UpgradesApplied++;
            CtLog.Info($"[World] host facility upgrades updated ({m.Upgrades?.Count ?? 0} owned); rechecking breakroom modules");
            Recheck();
            SharedUnlocks.RefreshCards();
        }

        internal static void Recheck()
        {
            try { Facility.onPurchaseUpgrade?.Invoke(); }
            catch (Exception e) { CtLog.Error("[World] facility recheck", e); }
        }

        internal static void Note(string what)
        {
            if (_logs++ < 40) CtLog.Info("[World] " + what);
        }

        internal static string Describe()
        {
            var c = Client;
            return $"client override {(c != null ? "on" : "off")}, facility {c?.FacilityUpgrades.Count ?? RunLifecycle.HostConfig?.FacilityUpgrades.Count ?? 0}, stat unlocks {c?.StatUnlocks.Count ?? 0}, xp {c?.Experience ?? 0}, sent {UpgradesSent}, applied {UpgradesApplied}, client purchases blocked {PurchasesBlocked}, client unlock flags blocked {UnlockFlagsKept}";
        }
    }

    [NetMessage(MsgIds.WorldBase + 19, HostOnly = true)]
    public struct HostFacilitiesMsg : INetMessage
    {
        public uint RunId; public List<string> Upgrades;
        public void Write(BitWriter w) { w.WriteVarUInt(RunId); SessionConfig.WriteStrings(w, Upgrades); }
        public void Read(BitReader r) { RunId = r.ReadVarUInt(); Upgrades = SessionConfig.ReadStrings(r); }
    }

    [HarmonyPatch(typeof(FacilityUpgrade), nameof(FacilityUpgrade.IsOwned))]
    internal static class Patch_FacilityUpgrade_IsOwned_Host
    {
        private static bool Prefix(FacilityUpgrade __instance, string facilityID, ref bool __result)
        {
            if (PersonalScope.Depth > 0) return true;
            var cfg = HostProgression.Client;
            if (cfg == null || __instance == null || CL_GameManager.IsIronKnuckle()) return true;
            __result = cfg.HasFacilityUpgrade(facilityID, __instance.id);
            return false;
        }
    }

    [HarmonyPatch(typeof(FacilityUpgrade), nameof(FacilityUpgrade.Purchase), new[] { typeof(StatManager.SaveData.Facility) })]
    internal static class Patch_FacilityUpgrade_Purchase_Host
    {
        private static bool Prefix(FacilityUpgrade __instance, StatManager.SaveData.Facility facility, out int __state)
        {
            __state = CL_GameManager.globalRoaches;
            if (HostProgression.Client == null) return true;
            if (SharedUnlocks.AskToBuy(__instance, facility?.id)) return false;
            HostProgression.PurchasesBlocked++;
            HostProgression.Note($"facility upgrade {__instance?.id} ({facility?.id}) not bought here: the host's upgrades shape the shared breakroom");
            return false;
        }

        private static void Postfix(FacilityUpgrade __instance, StatManager.SaveData.Facility facility, int __state)
        {
            if (!Net.IsHost) return;
            HostProgression.HostPurchased(__instance, facility?.id);
            SharedUnlocks.HostBought(__instance, facility?.id, __state - CL_GameManager.globalRoaches);
        }
    }

    internal static class PersonalScope
    {
        [ThreadStatic] internal static int Depth;
    }

    [HarmonyPatch(typeof(Cosmetic_Base), nameof(Cosmetic_Base.IsUnlocked))]
    internal static class Patch_Cosmetic_Base_IsUnlocked_Personal
    {
        private static void Prefix() => PersonalScope.Depth++;
        private static Exception Finalizer(Exception __exception) { PersonalScope.Depth--; return __exception; }
    }

    [HarmonyPatch(typeof(ProgressionUnlock), nameof(ProgressionUnlock.CheckUnlock))]
    internal static class Patch_ProgressionUnlock_CheckUnlock_Personal
    {
        private static void Prefix() => PersonalScope.Depth++;
        private static Exception Finalizer(Exception __exception) { PersonalScope.Depth--; return __exception; }
    }

    [HarmonyPatch(typeof(CL_ProgressionManager), nameof(CL_ProgressionManager.HasProgressionUnlock))]
    internal static class Patch_CL_ProgressionManager_HasProgressionUnlock_Host
    {
        private static bool Prefix(string unlockName, ref bool __result)
        {
            if (PersonalScope.Depth > 0) return true;
            var cfg = HostProgression.Client;
            if (cfg == null) return true;
            __result = cfg.UnlockAll || cfg.Competitive || cfg.HasProgression(unlockName);
            return false;
        }
    }

    [HarmonyPatch(typeof(Item), nameof(Item.IsUnlocked))]
    internal static class Patch_Item_IsUnlocked_Host
    {
        private static bool Prefix(Item __instance, ref bool __result)
        {
            if (__instance == null || __instance.unlockType != Item.UnlockType.stat) return true;
            var cfg = HostProgression.Client;
            if (cfg == null) return true;
            __result = cfg.HasStatUnlock(HostProgression.StatKey(__instance));
            return false;
        }
    }

    [HarmonyPatch(typeof(Perk), nameof(Perk.CanSpawn))]
    internal static class Patch_Perk_CanSpawn_HostExperience
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(out int __state)
        {
            __state = int.MinValue;
            var cfg = HostProgression.Client;
            if (cfg == null) return;
            __state = CL_ProgressionManager.playerExperience;
            CL_ProgressionManager.playerExperience = cfg.Experience;
        }

        private static Exception Finalizer(Exception __exception, int __state)
        {
            if (__state != int.MinValue) CL_ProgressionManager.playerExperience = __state;
            return __exception;
        }
    }
}
