using System;
using System.Collections.Generic;
using ClimbTogether.Game.World;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    [NetMessage(MsgIds.PlayersBase + 47, RateLimit = 20)]
    public struct DiskSaveAddedMsg : INetMessage
    {
        public string Computer; public int Capacity; public ushort Level; public Vector3 LocalPos; public float GooRelative; public float LocalYaw; public float Travel;
        public bool Valid => !string.IsNullOrEmpty(Computer) && Finite.Ok(LocalPos) && Finite.Ok(GooRelative) && Finite.Ok(LocalYaw) && Finite.Ok(Travel);
        public void Write(BitWriter w) { w.WriteString(Computer ?? "", 96); w.WriteVarInt(Capacity); w.WriteUShort(Level); w.WriteFloat(LocalPos.x); w.WriteFloat(LocalPos.y); w.WriteFloat(LocalPos.z); w.WriteFloat(GooRelative); w.WriteAngle(LocalYaw); w.WriteFloat(Travel); }
        public void Read(BitReader r) { Computer = r.ReadString(96); Capacity = r.ReadVarInt(); Level = r.ReadUShort(); LocalPos = new Vector3(r.ReadFloat(), r.ReadFloat(), r.ReadFloat()); GooRelative = r.ReadFloat(); LocalYaw = r.ReadAngle(); Travel = r.ReadFloat(); }
    }

    [NetMessage(MsgIds.PlayersBase + 48, HostOnly = true, RateLimit = 20)]
    public struct DiskLivesMsg : INetMessage
    {
        public byte[] Data;
        public void Write(BitWriter w) => w.WriteBlob(Data);
        public void Read(BitReader r) => Data = r.ReadBlob(16 * 1024);
    }

    [NetMessage(MsgIds.PlayersBase + 49, HostOnly = true, RateLimit = 5)]
    public struct TeamReviveMsg : INetMessage
    {
        public string Computer; public int LivesLeft; public ushort Level; public float Travel; public int Revives; public Vector3 Spot; public int Seed;
        public bool Reloads => Travel >= 0f;
        public void Write(BitWriter w) { w.WriteString(Computer ?? "", 96); w.WriteVarInt(LivesLeft); w.WriteUShort(Level); w.WriteFloat(Travel); w.WriteVarInt(Revives); w.WriteFloat(Spot.x); w.WriteFloat(Spot.y); w.WriteFloat(Spot.z); w.WriteInt(Seed); }
        public void Read(BitReader r) { Computer = r.ReadString(96); LivesLeft = r.ReadVarInt(); Level = r.ReadUShort(); Travel = r.ReadFloat(); Revives = r.ReadVarInt(); Spot = new Vector3(r.ReadFloat(), r.ReadFloat(), r.ReadFloat()); Seed = r.ReadInt(); }
    }

    public sealed class TeamReviveModule : CtModule
    {
        public override string Name => "TeamRevive";
        public override int Order => 13;

        public override void Init()
        {
            Net.On<DiskSaveAddedMsg>(TeamRevive.OnDiskSave);
            Net.On<DiskLivesMsg>(TeamRevive.OnLives);
            Net.On<TeamReviveMsg>(TeamRevive.OnRevive);
            JoinSync.Register("disklives", 41, w => w.WriteBlob(TeamDisks.Pack()), r => { var data = r.ReadBlob(16 * 1024); if (!r.Overflow) TeamRevive.ApplyLives(data); });
            DeathFlow.TryTeamRevive = TeamRevive.HostTryRevive;
            DiskMigration.Init();
        }

        public override void Update() { TeamRevive.Tick(); ReloadSpot.Tick(); CoopSaves.Tick(); }
        public override void OnSessionStarted() => TeamRevive.Reset();
        public override void OnSceneLoaded(string sceneName)
        {
            DiskReload.Abort("scene " + sceneName + " loaded");
            TeamRevive.OnGameOver();
        }
        public override void OnSessionEnded(string reason) { TeamRevive.EndCopy(); TeamRevive.Reset(); CoopSaves.Cancel("session ended"); }
        public override void OnPeerJoined(NetPeerInfo peer) { if (Net.IsHost) TeamRevive.SendLives(Target.ToPeer(peer.Id)); }
    }

    public static class TeamRevive
    {
        internal static float SavedTravel { get; private set; } = -1f;

        internal static int ReviveCount
        {
            get => StatManager.sessionStats != null ? StatManager.GetStatisticInt(StatManager.sessionStats, "revives") : 0;
            set
            {
                var stats = StatManager.sessionStats;
                if (stats == null || value == ReviveCount) return;
                stats.UpdateStatistic("revives", Mathf.Max(0, value), StatManager.Statistic.DataType.Int, StatManager.Statistic.ModType.Set);
            }
        }
        private static uint _run = uint.MaxValue;
        public static int Revives;
        public static string Last = "-";

        private static bool _wipeOnRespawn;
        private static bool _hostCopy;

        internal static void Reset() { _run = uint.MaxValue; _wipeOnRespawn = false; SavedTravel = -1f; DiskReload.Abort("run reset"); }

        internal static void Tick()
        {
            if (!Net.IsHost || !RunLifecycle.HostRunActive || _run == RunLifecycle.RunId) return;
            _run = RunLifecycle.RunId;
            SavedTravel = -1f;
            DiskReload.Abort("new run");
            SendLives(Target.Others);
        }

        internal static void SendLives(Target to)
        {
            Net.Send(new DiskLivesMsg { Data = TeamDisks.Pack() }, to, Delivery.Reliable);
        }

        internal static void EndCopy()
        {
            if (_hostCopy) TeamDisks.Clear();
            _hostCopy = false;
        }

        internal static void ApplyLives(byte[] data)
        {
            if (Net.IsHost || data == null) return;
            _hostCopy = true;
            TeamDisks.Apply(data);
            CtLog.Info($"[Saves] host: team disk lives {TeamDisks.Total}");
            DiskMigration.Refresh();
        }

        internal static DiskSaveAddedMsg DescribeSpot(string computer, int capacity, Vector3 computerWorld)
        {
            var p = ENT_Player.playerObject;
            Vector3 spot = p != null ? p.transform.position : computerWorld;
            ushort lvl = LevelSpace.ToLocal(computerWorld, out _);
            Vector3 local = LevelSpace.ToLocal(lvl, spot);
            float yaw = 0f;
            if (p != null && LevelSpace.TryGetLevel(lvl, out var root)) yaw = p.transform.eulerAngles.y - root.eulerAngles.y;
            float goo = -30f;
            try
            {
                var floor = DEN_DeathFloor.instance;
                if (floor != null && p != null) goo = Mathf.Min(floor.transform.position.y - p.transform.position.y, -8f);
            }
            catch { }
            return new DiskSaveAddedMsg { Computer = computer, Capacity = capacity, Level = lvl, LocalPos = local, GooRelative = goo, LocalYaw = yaw, Travel = CL_GameManager.gMan != null ? CL_GameManager.GetPlayerLastTravelDistance() : 0f };
        }

        internal static void LocalDiskSave(string computer, int capacity, Vector3 computerWorld)
        {
            var m = DescribeSpot(computer, capacity, computerWorld);
            CtLog.Info($"[Saves] disk save at computer '{computer}' (+{capacity}) in level {m.Level} {Rejoin.LevelName(m.Level)}");
            if (Net.IsHost) OnDiskSave(m, new MessageContext(Net.LocalPeer, Net.Time, Delivery.Reliable));
            else Net.Send(m, Target.Host, Delivery.Reliable);
        }

        internal static void OnDiskSave(DiskSaveAddedMsg m, MessageContext ctx)
        {
            if (!Net.IsHost) return;
            if (m.Capacity <= 0 || m.Capacity > 20 || !m.Valid) return;
            bool byHost = ctx.Sender == Net.LocalPeer;
            var disk = DiskReload.Save(m, ctx.Sender);
            if (disk == null) return;
            if (!byHost) disk.amount += m.Capacity;
            string who = Net.GetPeer(ctx.Sender)?.Name ?? "#" + ctx.Sender;
            CtLog.Info($"[Saves] {who} saved at '{m.Computer}' (+{m.Capacity}): team disk lives {TeamDisks.Total}");
            Notices.Broadcast($"{who} saved at a computer: the team has {TeamDisks.Total} {(TeamDisks.Total == 1 ? "life" : "lives")}");
            SendLives(Target.Others);
            DiskMigration.Refresh();
            CoopSaves.RememberDiskSave(m, ctx.Sender);
            if (!byHost) CoopSaves.WriteLastSession(false);
        }

        internal static void OnLives(DiskLivesMsg m, MessageContext ctx)
        {
            if (ctx.FromHost) ApplyLives(m.Data);
        }

        internal static bool HostTryRevive()
        {
            var disk = TeamDisks.Newest;
            if (disk == null) return false;
            TeamDisks.Take(disk, 1);
            Revives++;
            Rejoin.ReviveAbsent();
            string levelName = DiskReload.HasWorld(disk) ? disk.levelData[0].levelName : "";
            ushort at = FindLevel(levelName);
            int left = TeamDisks.Total;
            if (DiskReload.TryBegin(disk))
            {
                Last = $"'{disk.id}' level {at} {levelName}, {left} left (world reloaded)";
                CtLog.Info($"[Saves] everybody is dead and the team has a disk life: reloading the world from {Last}");
                Net.Send(new TeamReviveMsg { Computer = disk.id, LivesLeft = left, Level = at, Travel = disk.playerTravelDistance, Revives = ReviveCount, Spot = DiskReload.SpotOf(disk), Seed = WorldLoader.instance.seed }, Target.All, Delivery.Reliable);
                SendLives(Target.Others);
                return true;
            }
            ushort level = 0;
            Vector3 local = Vector3.zero;
            float yaw = 0f;
            if (LevelSpace.TryGetLevel(at, out var t) && t != null)
            {
                var ml = t.GetComponent<M_Level>();
                if (ml != null)
                {
                    var spot = Breakrooms.SpawnPoint(ml, out var anchor);
                    level = at; local = LevelSpace.ToLocal(at, spot);
                    if (anchor != null) yaw = anchor.eulerAngles.y + 180f;
                }
            }
            Last = $"'{disk.id}' level {at} {levelName}, {left} left";
            CtLog.Info($"[Saves] everybody is dead and the team has a disk life: using {(level != 0 ? "" : "(break room not loaded any more: next break room above each death) ")}{Last}");
            float below = -DiskReload.GooRelative(disk);
            DeathFlow.AssignAllDead(level, local, yaw, massBelow: level != 0 ? below : Mathf.Min(below, 30f));
            Net.Send(new TeamReviveMsg { Computer = disk.id, LivesLeft = left, Level = at, Travel = -1f, Revives = ReviveCount }, Target.All, Delivery.Reliable);
            SendLives(Target.Others);
            return true;
        }

        private static ushort FindLevel(string levelName)
        {
            if (!string.IsNullOrEmpty(levelName))
                foreach (var kv in LevelSpace.Levels)
                    if (kv.Value != null && Rejoin.LevelName(kv.Key) == levelName) return kv.Key;
            return 0;
        }

        internal static void OnRevive(TeamReviveMsg m, MessageContext ctx)
        {
            if (!ctx.FromHost) return;
            SavedTravel = Finite.Ok(m.Travel) ? m.Travel : -1f;
            if (Net.IsClient)
            {
                ReviveCount = m.Revives;
                if (m.Reloads && Finite.Ok(m.Spot)) ReloadSpot.Expect(m.Spot);
                if (m.Reloads && WorldLoader.instance != null) WorldLoader.instance.seed = m.Seed;
            }
            var p = ENT_Player.playerObject;
            CtLog.Info($"[Saves] team revive at '{m.Computer}' (level {m.Level}), {m.LivesLeft} lives left");
            if (p != null && Spectator.IsOutOfPlay(p)) _wipeOnRespawn = true;
            else if (p != null) WipeLikeDiskRevive(p);
            try
            {
                string text = m.LivesLeft > 0 ? $"<size=28>Life Lost. {m.LivesLeft} {(m.LivesLeft == 1 ? "Life" : "Lives")} Remaining." : "<size=28>No Lives Remaining.\nGood Luck.";
                CL_UIManager.instance?.highscoreHeader?.ShowText(text);
            }
            catch { }
        }

        internal static void OnLocalRespawned(ENT_Player p)
        {
            if (!_wipeOnRespawn || p == null) return;
            _wipeOnRespawn = false;
            WipeLikeDiskRevive(p);
        }

        internal static void OnGameOver() => _wipeOnRespawn = false;

        private static void RemovePerksLostOnDeath(ENT_Player p)
        {
            foreach (var perk in new List<Perk>(p.perks))
            {
                if (perk == null || perk.modules == null || !perk.modules.Exists(m => m is PerkModule_RemoveOnDeath)) continue;
                try
                {
                    perk.RemoveFromPlayer();
                    CtLog.Info($"[Saves] disk revive: perk {perk.id} removed like vanilla");
                }
                catch (Exception e) { CtLog.Warn($"[Saves] disk revive: removing perk {perk.id}: {e.Message}"); }
            }
        }

        internal static void WipeLikeDiskRevive(ENT_Player p)
        {
            var inv = Inventory.instance;
            if (inv == null) return;
            Interact.RecoveryLocker.RecordBeforeWipe(p, p.HasPerk("Perk_AnomalousBonds"));
            string before = Rejoin.Summarize(p);
            try
            {
                bool bonds = p.HasPerk("Perk_AnomalousBonds");
                inv.RescanInventory();
                if (inv.itemHands != null)
                    for (int h = 0; h < inv.itemHands.Length; h++) if (inv.itemHands[h]?.currentItem != null) inv.DestroyItemInHand(h);
                bool hammer = false;
                var lost = bonds ? CL_AssetManager.GetItemObjectPrefab("Item_Floppy_Lost")?.GetComponent<Item_Object>() : null;
                if (bonds && lost == null) CtLog.Warn("[Saves] Anomalous Bonds: no Item_Floppy_Lost asset");
                int converted = 0, pouched = 0;
                var entangled = Game.Economy.CoopPerks.PerkModule_EntangledPouch.Local;
                foreach (var pouch in inv.GetAllPouches())
                {
                    if (pouch?.pouchItems == null) continue;
                    foreach (var it in new List<Item>(pouch.pouchItems))
                    {
                        if (it == null || it.hasBeenDestroyed) continue;
                        if (bonds || it.HasTag("savewithdisk")) hammer |= it.HasTag("hammer");
                        if (bonds && (lost == null || !it.HasTag("disk") || it.prefabName == lost.name)) continue;
                        if (!bonds && it.HasTag("savewithdisk")) continue;
                        pouch.RemoveItemFromPouch(it);
                        it.Destroy();
                        pouched++;
                        if (bonds)
                        {
                            var clone = lost.itemData.GetClone();
                            inv.AddItemToInventoryScreen(new Vector3(0f, 0f, 1f), clone, true, true, false);
                            converted++;
                        }
                    }
                }
                if (pouched > 0) CtLog.Info($"[Saves] disk revive: {pouched} item(s) in pockets and pouches {(bonds ? "turned into lost floppies" : "wiped")}");
                foreach (var it in new List<Item>(inv.bagItems))
                {
                    if (it == null) continue;
                    if (entangled != null && entangled.IsMirror(it)) continue;
                    if (bonds || it.HasTag("savewithdisk")) hammer |= it.HasTag("hammer");
                    if (bonds)
                    {
                        if (lost == null || !it.HasTag("disk") || it.prefabName == lost.name) continue;
                        var pos = it.bagPosition; var rot = it.bagRotation;
                        it.Destroy();
                        var clone = lost.itemData.GetClone();
                        clone.bagRotation = rot;
                        inv.AddItemToInventoryScreen(pos, clone, true, true, false);
                        converted++;
                        continue;
                    }
                    if (it.HasTag("savewithdisk")) continue;
                    it.Destroy();
                }
                if (bonds) CtLog.Info($"[Saves] Anomalous Bonds: {converted} disk(s) turned into lost floppies, the rest is kept");
                if (!hammer)
                {
                    var go = CL_AssetManager.GetAssetGameObject("Item_Hammer");
                    var io = go != null ? go.GetComponent<Item_Object>() : null;
                    if (io != null) inv.AddItemToInventoryScreen(new Vector3(0f, 0f, 1f), io.itemData.GetClone(), true, false);
                }
                inv.RescanInventory();
            }
            catch (Exception e) { CtLog.Warn("[Saves] disk revive inventory wipe: " + e.Message); }
            RemovePerksLostOnDeath(p);
            CtLog.Info($"[Saves] disk revive: inventory wiped like vanilla | before: {before} | after: {Rejoin.Summarize(p)}");
        }

        public static string Describe() => $"team disk lives {TeamDisks.Total} ({TeamDisks.All.Count} computers) revives {Revives} last {Last} | reload {DiskReload.Describe()} | {DiskMigration.Describe()}";
    }

    [HarmonyPatch(typeof(App_SavePage), nameof(App_SavePage.AddSave))]
    internal static class Patch_App_SavePage_AddSave
    {
        private static void Postfix(App_SavePage __instance, int capacity)
        {
            if (!Net.Active) return;
            DiskMigration.Here(__instance, out string id, out Vector3 pos);
            TeamRevive.LocalDiskSave(id, capacity, pos);
        }
    }
}
