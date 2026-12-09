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
        public string Computer; public int Capacity; public ushort Level; public Vector3 LocalPos; public float GooRelative; public float LocalYaw;
        public void Write(BitWriter w) { w.WriteString(Computer ?? "", 96); w.WriteVarInt(Capacity); w.WriteUShort(Level); w.WriteFloat(LocalPos.x); w.WriteFloat(LocalPos.y); w.WriteFloat(LocalPos.z); w.WriteFloat(GooRelative); w.WriteAngle(LocalYaw); }
        public void Read(BitReader r) { Computer = r.ReadString(96); Capacity = r.ReadVarInt(); Level = r.ReadUShort(); LocalPos = new Vector3(r.ReadFloat(), r.ReadFloat(), r.ReadFloat()); GooRelative = r.ReadFloat(); LocalYaw = r.ReadAngle(); }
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
        public string Computer; public int LivesLeft; public ushort Level;
        public void Write(BitWriter w) { w.WriteString(Computer ?? "", 96); w.WriteVarInt(LivesLeft); w.WriteUShort(Level); }
        public void Read(BitReader r) { Computer = r.ReadString(96); LivesLeft = r.ReadVarInt(); Level = r.ReadUShort(); }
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
            DeathFlow.TryTeamRevive = TeamRevive.HostTryRevive;
        }

        public override void Update() { TeamRevive.Tick(); CoopSaves.Tick(); }
        public override void OnSessionStarted() => TeamRevive.Reset();
        public override void OnSceneLoaded(string sceneName)
        {
            DiskReload.Abort("scene " + sceneName + " loaded");
            TeamRevive.OnGameOver();
            if (Net.IsClient) TeamRevive.Lives.Entries.Clear();
        }
        public override void OnSessionEnded(string reason) { TeamRevive.Reset(); CoopSaves.Cancel("session ended"); }
        public override void OnPeerJoined(NetPeerInfo peer) { if (Net.IsHost) TeamRevive.SendLives(Target.ToPeer(peer.Id)); }
    }

    public static class TeamRevive
    {
        public static readonly DiskLives Lives = new DiskLives();
        internal static DiskLives PendingLives;
        private static uint _run = uint.MaxValue;
        public static int Revives;
        public static string Last = "-";

        private static bool _wipeOnRespawn;

        internal static void Reset() { Lives.Entries.Clear(); _run = uint.MaxValue; _wipeOnRespawn = false; DiskReload.Reset(); }

        internal static void Tick()
        {
            if (!Net.IsHost || !RunLifecycle.HostRunActive || _run == RunLifecycle.RunId) return;
            _run = RunLifecycle.RunId;
            Lives.Entries.Clear();
            DiskReload.Reset();
            if (PendingLives != null)
            {
                foreach (var e in PendingLives.Entries) { e.Level = 0; Lives.Entries.Add(e); }
                PendingLives = null; CtLog.Info($"[Saves] continued run: team disk lives {Lives.Total}");
            }
            SendLives(Target.Others);
        }

        internal static void SendLives(Target to)
        {
            var w = new BitWriter(256);
            Lives.Write(w);
            Net.Send(new DiskLivesMsg { Data = w.ToArray() }, to, Delivery.Reliable);
        }

        internal static void LocalDiskSave(string computer, int capacity, Vector3 computerWorld)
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
            var m = new DiskSaveAddedMsg { Computer = computer, Capacity = capacity, Level = lvl, LocalPos = local, GooRelative = goo, LocalYaw = yaw };
            CtLog.Info($"[Saves] disk save at computer '{computer}' (+{capacity}) in level {lvl} {Rejoin.LevelName(lvl)}");
            if (Net.IsHost) OnDiskSave(m, new MessageContext(Net.LocalPeer, Net.Time, Delivery.Reliable));
            else Net.Send(m, Target.Host, Delivery.Reliable);
        }

        internal static void OnDiskSave(DiskSaveAddedMsg m, MessageContext ctx)
        {
            if (!Net.IsHost) return;
            if (m.Capacity <= 0 || m.Capacity > 20 || string.IsNullOrEmpty(m.Computer)) return;
            if (!Finite.Ok(m.LocalPos) || !Finite.Ok(m.GooRelative) || !Finite.Ok(m.LocalYaw)) return;
            Lives.Add(m.Computer, m.Capacity, m.Level, Rejoin.LevelName(m.Level), m.LocalPos.x, m.LocalPos.y, m.LocalPos.z, m.GooRelative);
            DiskReload.Capture(m.Computer, m.Level, m.LocalPos, m.LocalYaw, m.GooRelative, ctx.Sender);
            string who = Net.GetPeer(ctx.Sender)?.Name ?? "#" + ctx.Sender;
            CtLog.Info($"[Saves] {who} saved at '{m.Computer}' (+{m.Capacity}): team disk lives {Lives.Total}");
            Notices.Broadcast($"{who} saved at a computer: the team has {Lives.Total} {(Lives.Total == 1 ? "life" : "lives")}");
            SendLives(Target.Others);
        }

        internal static void OnLives(DiskLivesMsg m, MessageContext ctx)
        {
            if (!ctx.FromHost || Net.IsHost || m.Data == null) return;
            Lives.Read(new BitReader(m.Data));
            CtLog.Info($"[Saves] host: team disk lives {Lives.Total}");
        }

        internal static bool HostTryRevive()
        {
            var e = Lives.Consume();
            if (e == null) return false;
            Revives++;
            if (DiskReload.TryBegin(e.Computer))
            {
                Last = $"'{e.Computer}' level {e.Level} {e.LevelName}, {Lives.Total} left (world reloaded)";
                CtLog.Info($"[Saves] everybody is dead and the team has a disk life: reloading the world from {Last}");
                Net.Send(new TeamReviveMsg { Computer = e.Computer, LivesLeft = Lives.Total, Level = e.Level }, Target.All, Delivery.Reliable);
                SendLives(Target.Others);
                return true;
            }
            ushort level = 0;
            Vector3 local = Vector3.zero;
            float yaw = 0f;
            if (LevelSpace.TryGetLevel(e.Level, out var t) && t != null)
            {
                var ml = t.GetComponent<M_Level>();
                if (ml != null)
                {
                    var spot = Breakrooms.SpawnPoint(ml, out var anchor);
                    level = e.Level; local = LevelSpace.ToLocal(e.Level, spot);
                    if (anchor != null) yaw = anchor.eulerAngles.y + 180f;
                    try { if (DEN_DeathFloor.instance != null) DEN_DeathFloor.instance.SetHeight(Mathf.Min(DEN_DeathFloor.instance.transform.position.y, spot.y + Mathf.Min(e.GooRelative, -8f))); }
                    catch (Exception ex) { CtLog.Warn("[Saves] death floor: " + ex.Message); }
                }
            }
            Last = $"'{e.Computer}' level {e.Level} {e.LevelName}, {Lives.Total} left";
            CtLog.Info($"[Saves] everybody is dead and the team has a disk life: using {(level != 0 ? "" : "(break room not loaded any more: next break room above each death) ")}{Last}");
            DeathFlow.AssignAllDead(level, local, yaw);
            Net.Send(new TeamReviveMsg { Computer = e.Computer, LivesLeft = Lives.Total, Level = e.Level }, Target.All, Delivery.Reliable);
            SendLives(Target.Others);
            return true;
        }

        internal static void OnRevive(TeamReviveMsg m, MessageContext ctx)
        {
            if (!ctx.FromHost) return;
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

        internal static void WipeLikeDiskRevive(ENT_Player p)
        {
            var inv = Inventory.instance;
            if (inv == null) return;
            string before = Rejoin.Summarize(p);
            try
            {
                if (p.HasPerk("Perk_AnomalousBonds")) { CtLog.Info("[Saves] Anomalous Bonds: the inventory is kept"); return; }
                inv.RescanInventory();
                if (inv.itemHands != null)
                    for (int h = 0; h < inv.itemHands.Length; h++) if (inv.itemHands[h]?.currentItem != null) inv.DestroyItemInHand(h);
                bool hammer = false;
                foreach (var it in new List<Item>(inv.bagItems))
                {
                    if (it == null) continue;
                    if (it.HasTag("savewithdisk")) { if (it.HasTag("hammer")) hammer = true; continue; }
                    it.Destroy();
                }
                if (!hammer)
                {
                    var go = CL_AssetManager.GetAssetGameObject("Item_Hammer");
                    var io = go != null ? go.GetComponent<Item_Object>() : null;
                    if (io != null) inv.AddItemToInventoryScreen(new Vector3(0f, 0f, 1f), io.itemData.GetClone(), true, false);
                }
                inv.RescanInventory();
            }
            catch (Exception e) { CtLog.Warn("[Saves] disk revive inventory wipe: " + e.Message); }
            CtLog.Info($"[Saves] disk revive: inventory wiped like vanilla | before: {before} | after: {Rejoin.Summarize(p)}");
        }

        public static string Describe() => $"team disk lives {Lives.Total} ({Lives.Entries.Count} computers) revives {Revives} last {Last} | reload {DiskReload.Describe()}";
    }

    [HarmonyPatch(typeof(App_SavePage), nameof(App_SavePage.AddSave))]
    internal static class Patch_App_SavePage_AddSave
    {
        private static void Postfix(App_SavePage __instance, int capacity)
        {
            if (!Net.Active) return;
            string id = "computer";
            Vector3 pos = ENT_Player.playerObject != null ? ENT_Player.playerObject.transform.position : Vector3.zero;
            try
            {
                var comp = Traverse.Create(__instance).Field("window").Field("os").Field("worldInterface").GetValue<OS_Computer_Interface>();
                if (comp != null) { id = comp.computerID ?? id; pos = comp.transform.position; }
            }
            catch (Exception e) { CtLog.Debug("[Saves] save computer lookup: " + e.Message); }
            TeamRevive.LocalDiskSave(id, capacity, pos);
        }
    }
}
