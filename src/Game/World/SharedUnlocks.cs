using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.World
{
    public enum UnlockKind : byte { Achievement, Flag, Upgrade, Location }

    [NetMessage(MsgIds.WorldBase + 22)]
    public struct UnlockMsg : INetMessage
    {
        public UnlockKind Kind; public string Id, Data;
        public void Write(BitWriter w) { w.WriteByte((byte)Kind); w.WriteString(Id, FlagSync.MaxName); w.WriteString(Data ?? "", FlagSync.MaxData); }
        public void Read(BitReader r) { Kind = (UnlockKind)r.ReadByte(); Id = r.ReadString(FlagSync.MaxName); Data = r.ReadString(FlagSync.MaxData); }
    }

    [NetMessage(MsgIds.WorldBase + 23, RateLimit = 10)]
    public struct BuyUpgradeMsg : INetMessage
    {
        public string Facility, Upgrade; public int Shared;
        public void Write(BitWriter w) { w.WriteString(Facility, FlagSync.MaxName); w.WriteString(Upgrade, FlagSync.MaxName); w.WriteVarInt(Shared); }
        public void Read(BitReader r) { Facility = r.ReadString(FlagSync.MaxName); Upgrade = r.ReadString(FlagSync.MaxName); Shared = r.ReadVarInt(); }
    }

    [NetMessage(MsgIds.WorldBase + 24, HostOnly = true)]
    public struct UpgradeBoughtMsg : INetMessage
    {
        public string Facility, Upgrade; public int FromBank; public bool Ok;
        public void Write(BitWriter w) { w.WriteString(Facility, FlagSync.MaxName); w.WriteString(Upgrade, FlagSync.MaxName); w.WriteVarInt(FromBank); w.WriteBool(Ok); }
        public void Read(BitReader r) { Facility = r.ReadString(FlagSync.MaxName); Upgrade = r.ReadString(FlagSync.MaxName); FromBank = r.ReadVarInt(); Ok = r.ReadBool(); }
    }

    [NetMessage(MsgIds.WorldBase + 25, HostOnly = true)]
    public struct RunCheatedMsg : INetMessage
    {
        public uint RunId;
        public void Write(BitWriter w) => w.WriteVarUInt(RunId);
        public void Read(BitReader r) => RunId = r.ReadVarUInt();
    }

    internal static class SharedUnlocks
    {
        public static readonly RunSetting Setting = new RunSetting("ct_unlocks", "Unlocks & achievements",
            "Purchases and new places count for every player. No leaderboards.",
            ConfigKeys.Rules, "UnlocksAndAchievements",
            "Players earn achievements in multiplayer, and unlocks bought or discovered by one player are saved for every player. Leaderboards stay off. The host's setting decides for the run; it can also be switched in the run settings before a run starts.", false);

        private const string VisitedPrefix = "hasvisited-", ExperienceStat = "progression-experience";
        private const float SaveDelay = 0.5f;
        private static readonly string[] RunFlags = { "sinkcode", "chutecode", "diverfrequency", "diveramplitude" };

        private static readonly AccessTools.FieldRef<CL_AchievementManager, Dictionary<string, CL_AchievementManager.GameAchievement>> Achievements =
            AccessTools.FieldRefAccess<CL_AchievementManager, Dictionary<string, CL_AchievementManager.GameAchievement>>("achievementDictionary");
        private static readonly AccessTools.FieldRef<App_Facility_Card, FacilityUpgrade> CardUpgrade = AccessTools.FieldRefAccess<App_Facility_Card, FacilityUpgrade>("upgrade");
        private static readonly AccessTools.FieldRef<App_Facility_Card, StatManager.SaveData.Facility> CardFacility = AccessTools.FieldRefAccess<App_Facility_Card, StatManager.SaveData.Facility>("facility");

        private const int MaxRun = 256;
        private struct Earned { public UnlockMsg Unlock; public int Experience; }
        private static readonly List<Earned> _unsaved = new List<Earned>();
        private static readonly List<UnlockMsg> _waiting = new List<UnlockMsg>(), _run = new List<UnlockMsg>();
        private static readonly Dictionary<string, int> _paidFromBank = new Dictionary<string, int>();
        private static readonly HashSet<string> _shared = new HashSet<string>();
        private static readonly HashSet<string> _reached = new HashSet<string>(), _credited = new HashSet<string>();
        private static bool _applying;
        private static uint _cheatedRun;
        private static float _saveAt;
        internal static int WorldAchievement;
        public static int Sent, Received, Saves;

        public static bool On => Setting.Enabled;

        internal static bool Active => Net.Active && CL_GameManager.gMan != null && !NetScene.InMenu && On && !Cheated;

        private static bool Cheated => ProgressionGuards.Cheated || (_cheatedRun != 0 && _cheatedRun == RunLifecycle.CurrentRunId);

        internal static void Init()
        {
            Net.On<UnlockMsg>(OnUnlock);
            Net.On<BuyUpgradeMsg>(OnBuy);
            Net.On<UpgradeBoughtMsg>(OnBought);
            Net.On<RunCheatedMsg>((m, ctx) => { if (Net.IsClient && ctx.FromHost) MarkCheated(m.RunId); });
            Diagnostics.Register("Unlocks", Describe);
            JoinSync.Register("unlocks", 25, WriteRun, ReadRun);
        }

        internal static void SceneLoaded() { Flush(); _shared.Clear(); _reached.Clear(); _credited.Clear(); _run.Clear(); }

        internal static void SessionEnded() { Flush(); _waiting.Clear(); _run.Clear(); _cheatedRun = 0; }

        private static void MarkCheated(uint run)
        {
            if (_cheatedRun == run) return;
            _cheatedRun = run;
            if (On) CtLog.Info($"[World] the host used cheats in run {run}: nothing is unlocked for the rest of it");
        }

        private static void WriteRun(BitWriter w)
        {
            w.WriteVarUInt(_cheatedRun);
            int n = Mathf.Min(_run.Count, MaxRun);
            w.WriteVarUInt((uint)n);
            for (int i = 0; i < n; i++) _run[i].Write(w);
        }

        private static void ReadRun(BitReader r)
        {
            uint cheated = r.ReadVarUInt();
            if (!r.Overflow && cheated != 0) MarkCheated(cheated);
            uint n = r.ReadVarUInt();
            if (n > MaxRun) { r.MarkOverflow(); return; }
            for (uint i = 0; i < n && !r.Overflow; i++)
            {
                var m = new UnlockMsg();
                m.Read(r);
                if (!r.Overflow) _waiting.Add(m);
            }
        }

        private static void Remember(UnlockMsg m)
        {
            if (Net.IsHost && _run.Count < MaxRun) _run.Add(m);
        }

        internal static void Tick()
        {
            if (Net.IsHost && RunLifecycle.HostRunActive && _cheatedRun != RunLifecycle.RunId && ProgressionGuards.Cheated)
            {
                MarkCheated(RunLifecycle.RunId);
                Net.Send(new RunCheatedMsg { RunId = _cheatedRun }, Target.Others);
            }
            if (_waiting.Count > 0 && Active)
            {
                var list = _waiting.ToArray();
                _waiting.Clear();
                foreach (var m in list) Receive(m, true);
            }
            if ((_unsaved.Count > 0 || _paidFromBank.Count > 0) && Time.unscaledTime >= _saveAt) Flush();
        }

        internal static void Flush()
        {
            if (_unsaved.Count == 0 && _paidFromBank.Count == 0) return;
            var list = _unsaved.ToArray();
            var paid = _paidFromBank.ToArray();
            _unsaved.Clear(); _paidFromBank.Clear();
            if (!ProgressionGuards.Persist(data =>
            {
                foreach (var e in list) Store(data, e.Unlock, e.Experience);
                foreach (var p in paid) { var bank = data.GetRoachBankByID(p.Key); bank.value = Mathf.Max(0, bank.value - p.Value); }
            })) return;
            Saves++;
            CtLog.Info($"[World] saved {list.Length} unlock(s) to this player's profile: {string.Join(", ", list.Select(e => e.Unlock.Id))}");
        }

        private static void Store(StatManager.SaveData data, UnlockMsg m, int experience)
        {
            switch (m.Kind)
            {
                case UnlockKind.Achievement:
                    if (data.GetFlagState(m.Id)) return;
                    data.SaveFlag(m.Id, true);
                    if (experience > 0 && data.gameStats != null)
                        data.gameStats.SetStatistic(ExperienceStat, StatManager.GetStatisticInt(data.gameStats, ExperienceStat) + experience, StatManager.Statistic.DataType.Int);
                    break;
                case UnlockKind.Flag: data.SaveFlag(m.Id, true, m.Data ?? ""); break;
                case UnlockKind.Upgrade: data.GetFacility(m.Data).GetOrCreateUpgrade(m.Id).owned = true; break;
            }
        }

        private static void PaidFromBank(int amount)
        {
            string bank = CL_GameManager.GetBaseGamemode()?.GetRoachBankID();
            if (amount <= 0 || bank == null) return;
            _paidFromBank.TryGetValue(bank, out int before);
            _paidFromBank[bank] = before + amount;
            _saveAt = Time.unscaledTime + SaveDelay;
        }

        private static CL_AchievementManager.GameAchievement Find(string id)
        {
            var all = CL_AchievementManager.instance != null ? Achievements(CL_AchievementManager.instance) : null;
            return all != null && id != null && all.TryGetValue(id, out var a) ? a : null;
        }

        internal static bool Has(string achievement) => Find(achievement)?.flagged ?? false;

        private static void Earn(UnlockKind kind, string id, string data = "")
        {
            data = data ?? "";
            _unsaved.RemoveAll(e => e.Unlock.Kind == kind && e.Unlock.Id == id && (kind != UnlockKind.Upgrade || e.Unlock.Data == data));
            if (kind == UnlockKind.Flag && ProgressionGuards.FlagSaved(id, data)) return;
            _unsaved.Add(new Earned { Unlock = new UnlockMsg { Kind = kind, Id = id, Data = data }, Experience = kind == UnlockKind.Achievement ? Find(id)?.xp ?? 0 : 0 });
            _saveAt = Time.unscaledTime + SaveDelay;
        }

        private static void Share(UnlockKind kind, string id, string data = "")
        {
            if (!_shared.Add((byte)kind + "|" + id + "|" + data)) return;
            Sent++;
            CtLog.Info($"[World] sharing {kind} '{id}' with every player");
            var m = new UnlockMsg { Kind = kind, Id = id, Data = data ?? "" };
            Remember(m);
            Net.Send(m, Target.Others);
        }

        internal static void AchievementSet(string id, bool had)
        {
            if (_applying || !Active || Find(id) == null) return;
            if (!had && Has(id)) Earn(UnlockKind.Achievement, id);
            if (WorldAchievement > 0 && CL_GameManager.AreAchievementsAllowed()) Share(UnlockKind.Achievement, id);
        }

        private static bool Shareable(string flag) =>
            !string.IsNullOrEmpty(flag) && !FlagSync.IsLocalOnly(flag) && !FlagSync.IsUnlockFlag(flag) && Array.IndexOf(RunFlags, flag) < 0;

        internal static void FlagSaved(string name, string data)
        {
            if (_applying || !Active || !Shareable(name) || !FlagSync.Fits(name, data)) return;
            SaveFlag(name, data);
            Share(UnlockKind.Flag, name, data ?? "");
        }

        internal static void PlaceVisited(string name)
        {
            if (_applying || !name.StartsWith(VisitedPrefix, StringComparison.Ordinal) || !Active || _shared.Contains((byte)UnlockKind.Flag + "|" + name + "|")) return;
            Earn(UnlockKind.Flag, name);
            Share(UnlockKind.Flag, name);
        }

        private static void SaveFlag(string name, string data)
        {
            _applying = true;
            try { StatManager.saveData.SaveFlag(name, true, data ?? ""); }
            finally { _applying = false; }
            Earn(UnlockKind.Flag, name, data);
        }

        internal static bool CountsHere(UT_LocationDataCollector place)
        {
            if (!Active || place == null || string.IsNullOrEmpty(place.locationName)) return true;
            if (_credited.Remove(place.locationName)) { _reached.Add(place.locationName); return false; }
            if (_reached.Add(place.locationName))
                Share(UnlockKind.Location, place.locationName, place.unlockAchievement ? place.unlockVisitAmount + "|" + place.unlockName : "");
            return true;
        }

        private static void Credit(string place, string data)
        {
            if (_reached.Contains(place) || !_credited.Add(place)) return;
            StatManager.sessionStats.UpdateStatistic("ldc-" + place + "-totaltimesreached", 1, StatManager.Statistic.DataType.Int, StatManager.Statistic.ModType.Add);
            int bar = data.IndexOf('|');
            if (bar > 0 && int.TryParse(data.Substring(0, bar), out int needed) && StatManager.GetTotalStatisticInt("ldc-" + place + "-totaltimesreached") >= needed)
                Achieve(data.Substring(bar + 1));
        }

        private static void Achieve(string id)
        {
            bool had = Has(id);
            CL_AchievementManager.SetAchievementValue(id, true);
            if (!had && Has(id)) Earn(UnlockKind.Achievement, id);
        }

        private static void OnUnlock(UnlockMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal || string.IsNullOrEmpty(m.Id) || (m.Kind == UnlockKind.Upgrade && !ctx.FromHost)) return;
            if (Active) { Remember(m); Receive(m, ctx.FromHost); }
            else if (Net.IsClient && !Cheated && _waiting.Count < MaxRun) _waiting.Add(m);
        }

        private static void Receive(UnlockMsg m, bool fromHost)
        {
            string data = m.Data ?? "";
            Received++;
            CtLog.Info($"[World] unlocked by another player: {m.Kind} '{m.Id}'");
            _applying = true;
            try
            {
                switch (m.Kind)
                {
                    case UnlockKind.Achievement: Achieve(m.Id); break;
                    case UnlockKind.Flag: if (Shareable(m.Id)) SaveFlag(m.Id, data); break;
                    case UnlockKind.Upgrade: if (fromHost) Own(data, m.Id); break;
                    case UnlockKind.Location: Credit(m.Id, data); break;
                }
            }
            catch (Exception e) { CtLog.Error("[World] applying a shared unlock", e); }
            finally { _applying = false; }
        }

        private static void Own(string facility, string upgrade)
        {
            StatManager.saveData.GetFacility(facility).GetOrCreateUpgrade(upgrade).owned = true;
            Earn(UnlockKind.Upgrade, upgrade, facility);
        }

        internal static void HostBought(FacilityUpgrade upgrade, string facility, int fromBank)
        {
            if (!Active || upgrade == null || string.IsNullOrEmpty(facility)) return;
            PaidFromBank(fromBank);
            Own(facility, upgrade.id);
            Share(UnlockKind.Upgrade, upgrade.id, facility);
        }

        internal static bool AskToBuy(FacilityUpgrade upgrade, string facility)
        {
            if (!Active || upgrade == null || string.IsNullOrEmpty(facility)) return false;
            int shared = Mathf.Max(0, upgrade.GetCost(facility) - CL_GameManager.GetRoaches(global: true));
            Net.Send(new BuyUpgradeMsg { Facility = facility, Upgrade = upgrade.id, Shared = shared }, Target.Host);
            return true;
        }

        private static void OnBuy(BuyUpgradeMsg m, MessageContext ctx)
        {
            if (!Net.IsHost || ctx.IsLocal) return;
            var upgrade = Facility.GetFacilityFromID(m.Facility)?.GetUpgrades().Find(u => u != null && u.id == m.Upgrade);
            int cost = upgrade != null ? upgrade.GetCost(m.Facility) : 0;
            bool ok = Active && upgrade != null && RunLifecycle.HostRunActive && !CL_GameManager.IsIronKnuckle() && !upgrade.IsOwned(m.Facility) && !upgrade.IsLocked(m.Facility)
                && m.Shared >= 0 && m.Shared <= cost && CL_GameManager.GetRoaches() >= m.Shared;
            CtLog.Info($"[World] player {ctx.Sender} buys facility upgrade {m.Upgrade} ({m.Facility}) for {cost}, {m.Shared} from the shared roaches: {(ok ? "ok" : "refused")}");
            if (ok)
            {
                if (m.Shared > 0) CL_GameManager.AddRoaches(-m.Shared);
                Own(m.Facility, m.Upgrade);
                if (!string.IsNullOrEmpty(upgrade.purchaseFlag)) CL_GameManager.SetGameFlag(upgrade.purchaseFlag, true, "", save: true);
                Share(UnlockKind.Upgrade, m.Upgrade, m.Facility);
                HostProgression.HostPurchased(upgrade, m.Facility);
                HostProgression.Recheck();
                RefreshCards();
            }
            Net.Send(new UpgradeBoughtMsg { Facility = m.Facility, Upgrade = m.Upgrade, FromBank = ok ? cost - m.Shared : 0, Ok = ok }, Target.ToPeer(ctx.Sender));
        }

        private static void OnBought(UpgradeBoughtMsg m, MessageContext ctx)
        {
            if (!Net.IsClient || !ctx.FromHost) return;
            CtLog.Info($"[World] facility upgrade {m.Upgrade} ({m.Facility}): {(m.Ok ? $"bought, {m.FromBank} from this player's bank" : "the host refused the purchase")}");
            if (m.Ok && m.FromBank > 0)
            {
                CL_GameManager.AddRoaches(-m.FromBank, global: true);
                PaidFromBank(m.FromBank);
            }
            RefreshCards();
        }

        internal static void RefreshCards()
        {
            foreach (var card in UnityEngine.Object.FindObjectsByType<App_Facility_Card>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                var upgrade = CardUpgrade(card);
                var facility = CardFacility(card);
                if (upgrade != null && facility != null && card.purchasedObject != null) card.purchasedObject.SetActive(upgrade.IsOwned(facility.id));
            }
        }

        public static string Describe() => $"unlocks {(On ? "on" : "off")}{(Cheated ? " (cheated)" : "")}, sent {Sent}, received {Received}, unsaved {_unsaved.Count}, saves {Saves}";
    }

    [HarmonyPatch]
    internal static class SharedUnlockPatches
    {
        [HarmonyPatch(typeof(StatManager.SaveData), nameof(StatManager.SaveData.SaveFlag))]
        [HarmonyPostfix]
        private static void SaveFlagPostfix(StatManager.SaveData __instance, string name, bool flagged)
        {
            if (flagged && name != null && Net.Active && ReferenceEquals(__instance, StatManager.saveData)) SharedUnlocks.PlaceVisited(name);
        }

        [HarmonyPatch(typeof(UT_LocationDataCollector), nameof(UT_LocationDataCollector.LogData))]
        [HarmonyPrefix]
        private static bool LogDataPrefix(UT_LocationDataCollector __instance) => SharedUnlocks.CountsHere(__instance);

        [HarmonyPatch(typeof(FacilityUpgrade), nameof(FacilityUpgrade.IsLocked))]
        [HarmonyPrefix]
        private static bool IsLockedPrefix(FacilityUpgrade __instance, string facilityID, ref bool __result)
        {
            var cfg = HostProgression.Client;
            if (cfg == null || !SharedUnlocks.On) return true;
            __result = (!string.IsNullOrEmpty(__instance.unlockFlag) && !CL_GameManager.HasActiveFlag(__instance.unlockFlag, useUnlockAll: true))
                || (__instance.prerequisiteUpgrade != null && !cfg.HasFacilityUpgrade(facilityID, __instance.prerequisiteUpgrade.id));
            return false;
        }
    }

    [HarmonyPatch]
    internal static class WorldAchievementPatches
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(UT_AchievementSetter), nameof(UT_AchievementSetter.GetAchievement));
            yield return AccessTools.Method(typeof(ENV_RoachTrader), nameof(ENV_RoachTrader.OnPurchase));
            yield return AccessTools.EnumeratorMoveNext(AccessTools.Method(typeof(App_PerkPage), "StandardPurchaseSequence"));
            yield return AccessTools.EnumeratorMoveNext(AccessTools.Method(typeof(App_PerkPage), "UnstablePurchaseSequence"));
        }

        private static void Prefix() => SharedUnlocks.WorldAchievement++;
        private static Exception Finalizer(Exception __exception) { SharedUnlocks.WorldAchievement--; return __exception; }
    }
}
