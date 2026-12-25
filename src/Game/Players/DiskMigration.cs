using System;
using System.Collections.Generic;
using ClimbTogether.Game.Interact;
using ClimbTogether.Game.World;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    public enum DiskMoveKind : byte { MoveOne, MoveAll, Recycle, RemoveAll }

    [NetMessage(MsgIds.PlayersBase + 57, RateLimit = 10)]
    public struct DiskMoveMsg : INetMessage
    {
        public DiskMoveKind Kind; public string Source, Facility; public DiskSaveAddedMsg Here;
        public void Write(BitWriter w) { w.WriteByte((byte)Kind); w.WriteString(Source ?? "", 96); w.WriteString(Facility ?? "", 96); Here.Write(w); }
        public void Read(BitReader r) { Kind = (DiskMoveKind)r.ReadByte(); Source = r.ReadString(96); Facility = r.ReadString(96); Here.Read(r); }
    }

    [NetMessage(MsgIds.PlayersBase + 58, HostOnly = true, RateLimit = 20)]
    public struct DiskMoveResultMsg : INetMessage
    {
        public DiskMoveKind Kind; public string Source, Error;
        public void Write(BitWriter w) { w.WriteByte((byte)Kind); w.WriteString(Source ?? "", 96); w.WriteString(Error ?? "", 160); }
        public void Read(BitReader r) { Kind = (DiskMoveKind)r.ReadByte(); Source = r.ReadString(96); Error = r.ReadString(160); }
    }

    internal static class DiskMigration
    {
        private const string MigrateMenu = "migrate";
        private static readonly AccessTools.FieldRef<App_SavePage, OS_Window> Window = GameReflection.Ref<App_SavePage, OS_Window>("window");
        private static readonly AccessTools.FieldRef<OS_Window, OS_Manager> Os = GameReflection.Ref<OS_Window, OS_Manager>("os");
        private static readonly AccessTools.FieldRef<App_SavePage, List<App_SavePage_Migration_Card>> Cards = GameReflection.Ref<App_SavePage, List<App_SavePage_Migration_Card>>("migrationCards");
        private static readonly AccessTools.FieldRef<App_SavePage, string> CurrentMenu = GameReflection.Ref<App_SavePage, string>("currentMenu");

        public static int Moves, Recycles, Refused;
        public static string Last = "-";

        private static readonly System.Reflection.MethodInfo UpdateSaveText = GameReflection.Method(typeof(App_SavePage), "UpdateSaveText");

        internal static bool Available => Net.Active && UpdateSaveText != null && Window != null && Os != null && Cards != null && CurrentMenu != null;

        internal static void Init()
        {
            Net.On<DiskMoveMsg>(OnRequest);
            Net.On<DiskMoveResultMsg>(OnResult);
        }

        private static OS_Computer_Interface Computer(App_SavePage page)
        {
            var window = Window != null && page != null ? Window(page) : null;
            var os = Os != null && window != null ? Os(window) : null;
            return os != null ? os.worldInterface : null;
        }

        internal static void Here(App_SavePage page, out string id, out Vector3 pos)
        {
            id = "computer";
            pos = ENT_Player.playerObject != null ? ENT_Player.playerObject.transform.position : Vector3.zero;
            var computer = Computer(page);
            if (computer == null) return;
            id = computer.computerID ?? id;
            pos = computer.transform.position;
        }

        private static string HereId(App_SavePage page) { Here(page, out string id, out _); return id; }

        internal static bool IsTarget(string computer, string here)
        {
            var target = TeamDisks.Find(here) != null ? TeamDisks.Newest.id : here;
            return computer == target;
        }

        internal static void BuildCards(App_SavePage page)
        {
            var cards = Cards(page);
            if (cards != null) foreach (var c in cards) if (c != null) UnityEngine.Object.Destroy(c.gameObject);
            cards = Cards(page) = new List<App_SavePage_Migration_Card>();
            string here = HereId(page);
            if (TeamDisks.Find(here) == null)
                AddCard(page, cards, TeamDisks.Shown(here, 0, CL_GameManager.gMan != null ? CL_GameManager.GetPlayerLastTravelDistance() : 0f));
            foreach (var disk in CL_SaveManager.GetAllSaveStatesByType(CL_SaveManager.SaveState.SaveType.disk)) AddCard(page, cards, disk);
            if (page.noDisksDetected != null) page.noDisksDetected.SetActive(TeamDisks.Total <= 0);
        }

        private static void AddCard(App_SavePage page, List<App_SavePage_Migration_Card> cards, CL_SaveManager.SaveState disk)
        {
            var card = UnityEngine.Object.Instantiate(page.migrationCardAsset, page.migrationSaveRoot);
            card.Initialize(disk, page);
            cards.Add(card);
        }

        private static void Select(App_SavePage page, string computer)
        {
            var cards = Cards(page);
            if (cards == null || cards.Count == 0) return;
            var card = cards.Find(c => c.saveState.id == computer) ?? cards[cards.Count - 1];
            card.Select();
        }

        internal static void Refresh()
        {
            if (!Available) return;
            foreach (var page in UnityEngine.Object.FindObjectsByType<App_SavePage>(FindObjectsSortMode.None))
            {
                try
                {
                    if (OS_Manager.activeComputer != null) UpdateSaveText.Invoke(page, null);
                    if (CurrentMenu(page) != MigrateMenu) continue;
                    var info = page.migrationSettingInfobox;
                    string selected = info != null && info.saveState != null ? info.saveState.id : null;
                    BuildCards(page);
                    if (selected != null) Select(page, selected);
                }
                catch (Exception e) { CtLog.Warn("[Saves] refreshing the save page: " + e.Message); }
            }
        }

        internal static void Request(App_SavePage page, DiskMoveKind kind, string source)
        {
            Here(page, out string id, out Vector3 pos);
            var computer = Computer(page);
            string facility = computer != null ? computer.facilityID : "";
            Submit(new DiskMoveMsg { Kind = kind, Source = source, Facility = facility, Here = TeamRevive.DescribeSpot(id, 0, pos) });
        }

        internal static void Submit(DiskMoveMsg m)
        {
            if (Net.IsHost) OnRequest(m, new MessageContext(Net.LocalPeer, Net.Time, Delivery.Reliable));
            else Net.Send(m, Target.Host, Delivery.Reliable);
        }

        private static void OnRequest(DiskMoveMsg m, MessageContext ctx)
        {
            if (!Net.IsHost) return;
            string error = Apply(m, ctx.Sender);
            if (error != null)
            {
                Refused++;
                Last = $"{m.Kind} '{m.Source}' refused: {error}";
                CtLog.Info($"[Saves] #{ctx.Sender} {Last}");
            }
            else
            {
                TeamRevive.SendLives(Target.Others);
                Refresh();
            }
            var result = new DiskMoveResultMsg { Kind = m.Kind, Source = m.Source, Error = error };
            if (ctx.Sender == Net.LocalPeer) OnResult(result, ctx);
            else Net.Send(result, Target.ToPeer(ctx.Sender), Delivery.Reliable);
        }

        private static string Apply(DiskMoveMsg m, byte sender)
        {
            string who = Net.GetPeer(sender)?.Name ?? "#" + sender;
            if (DiskReload.Running) return "the world is being reloaded";
            if (m.Kind == DiskMoveKind.RemoveAll)
            {
                Last = $"{who} removed all disk lives";
                CtLog.Info("[Saves] " + Last);
                TeamDisks.Clear();
                return null;
            }
            if (m.Kind > DiskMoveKind.RemoveAll) return "unknown request";
            var source = TeamDisks.Find(m.Source);
            if (source == null || source.amount <= 0) return "no disks are left there";
            var facility = CL_AssetManager.GetFacilityAsset(m.Facility);
            if (facility == null) return "this computer belongs to no facility";
            if (m.Kind == DiskMoveKind.Recycle)
            {
                int n = source.amount;
                TeamDisks.Take(source, n);
                CL_GameManager.AddRoaches(facility.migrateRecycleReward * n);
                Recycles++;
                Report($"{who} recycled {Count(n)} from '{m.Source}'");
                return null;
            }
            if (!m.Here.Valid) return "bad position";
            var target = TeamDisks.Find(m.Here.Computer) != null ? TeamDisks.Newest : null;
            if (target == source) return "the disks are already at the newest save";
            int amount = m.Kind == DiskMoveKind.MoveAll ? source.amount : 1;
            int cost = facility.migrationCost * amount;
            if (CL_GameManager.GetRoaches() < cost) return $"not enough roaches ({cost} needed)";
            if (target == null) target = DiskReload.Save(m.Here, sender);
            if (target == null) return "the world could not be saved here";
            target.amount += amount;
            TeamDisks.Take(source, amount);
            CL_GameManager.AddRoaches(-cost);
            Moves++;
            Report($"{who} moved {Count(amount)} from '{m.Source}' to '{target.id}'");
            return null;
        }

        private static string Count(int n) => n == 1 ? "1 disk" : n + " disks";

        private static void Report(string text)
        {
            Last = text;
            CtLog.Info($"[Saves] {text}: team disk lives {TeamDisks.Total}, roaches {CL_GameManager.runRoaches}");
            Notices.Broadcast($"{text}: the team has {TeamDisks.Total} {(TeamDisks.Total == 1 ? "life" : "lives")}");
        }

        private static void OnResult(DiskMoveResultMsg m, MessageContext ctx)
        {
            if (!Net.IsHost && !ctx.FromHost) return;
            if (!string.IsNullOrEmpty(m.Error)) { Notices.Toast("Disks not changed: " + m.Error); return; }
            if (m.Kind == DiskMoveKind.RemoveAll || !Available) return;
            foreach (var page in UnityEngine.Object.FindObjectsByType<App_SavePage>(FindObjectsSortMode.None))
            {
                if (CurrentMenu(page) != MigrateMenu) continue;
                bool recycled = m.Kind == DiskMoveKind.Recycle;
                if (recycled && m.Source == HereId(page)) CL_GameManager.SetSafe(false);
                AudioManager.PlayUISound(recycled ? page.recycleSound : page.migrateSound);
                Select(page, m.Source);
            }
        }

        internal static void RemoveAll()
        {
            if (Net.IsClient && InteractScope.Mirroring) return;
            Submit(new DiskMoveMsg { Kind = DiskMoveKind.RemoveAll });
        }

        public static string Describe() => $"disk moves {Moves} recycles {Recycles} refused {Refused} last {Last}";
    }

    [HarmonyPatch(typeof(App_SavePage), nameof(App_SavePage.InitializeMigrationWindow))]
    internal static class Patch_App_SavePage_InitializeMigrationWindow
    {
        private static bool Prefix(App_SavePage __instance)
        {
            if (!DiskMigration.Available) return true;
            DiskMigration.BuildCards(__instance);
            return false;
        }
    }

    [HarmonyPatch(typeof(App_SavePage), nameof(App_SavePage.MigrateFromSaveState))]
    internal static class Patch_App_SavePage_MigrateFromSaveState
    {
        private static bool Prefix(App_SavePage __instance, CL_SaveManager.SaveState saveState, bool all)
        {
            if (!DiskMigration.Available) return true;
            if (saveState == null) return false;
            AudioManager.PlayUISound(__instance.migrateLoadSound);
            DiskMigration.Request(__instance, all ? DiskMoveKind.MoveAll : DiskMoveKind.MoveOne, saveState.id);
            return false;
        }
    }

    [HarmonyPatch(typeof(App_SavePage), nameof(App_SavePage.RecycleSaveState))]
    internal static class Patch_App_SavePage_RecycleSaveState
    {
        private static bool Prefix(App_SavePage __instance, CL_SaveManager.SaveState saveState)
        {
            if (!DiskMigration.Available) return true;
            if (saveState != null) DiskMigration.Request(__instance, DiskMoveKind.Recycle, saveState.id);
            return false;
        }
    }

    [HarmonyPatch(typeof(App_SavePage_Migration_Infobox), nameof(App_SavePage_Migration_Infobox.Initialize))]
    internal static class Patch_App_SavePage_Migration_Infobox_Initialize
    {
        private static void Postfix(App_SavePage_Migration_Infobox __instance, CL_SaveManager.SaveState state, App_SavePage app)
        {
            if (!DiskMigration.Available || state == null || app == null || __instance.saveButtonGroup == null) return;
            DiskMigration.Here(app, out string here, out _);
            __instance.saveButtonGroup.SetActive(!DiskMigration.IsTarget(state.id, here));
        }
    }

    [HarmonyPatch(typeof(UT_GameStateController), nameof(UT_GameStateController.RemoveRevives))]
    internal static class Patch_UT_GameStateController_RemoveRevives
    {
        private static void Postfix() { if (Net.Active) DiskMigration.RemoveAll(); }
    }

}
