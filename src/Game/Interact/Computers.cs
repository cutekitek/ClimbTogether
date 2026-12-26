using System;
using System.Collections.Generic;
using System.Reflection;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Events;

namespace ClimbTogether.Game.Interact
{
    public static class Computers
    {
        private static readonly Dictionary<int, bool> _localOnly = new Dictionary<int, bool>();
        public static int LocalPresses;

        private static readonly AccessTools.FieldRef<App_PerkPage, App_PerkPage_Card> SelectedCard = AccessTools.FieldRefAccess<App_PerkPage, App_PerkPage_Card>("selectedCard");
        private static readonly AccessTools.FieldRef<App_SavePage, bool> SaveBusy = AccessTools.FieldRefAccess<App_SavePage, bool>("busy");
        private static readonly AccessTools.FieldRef<OS_Manager.DiskController, bool> LoadingDisks = AccessTools.FieldRefAccess<OS_Manager.DiskController, bool>("isLoadingDisks");

        private static object _purchase;
        private static App_PerkPage _page;
        private static bool _stepping, _owed;

        public static void Reset() => _localOnly.Clear();

        public static void OnLevelIndexed(ushort level, Transform root)
        {
            if (root == null) return;
            foreach (var pc in root.GetComponentsInChildren<OS_Computer_Interface>(true))
                if (pc != null && pc.lever != null) _localOnly[pc.lever.GetInstanceID()] = true;
        }

        public static bool IsLocalOnly(Component c)
        {
            if (c == null) return false;
            int key = c.GetInstanceID();
            if (_localOnly.TryGetValue(key, out bool v)) return v;
            v = c.GetComponentInParent<OS_Computer_Interface>() != null;
            if (!v) v = PrivateChambers.IsEntryControl(c);
            if (!v && c is CL_Button b)
            {
                v = TargetsComputer(b.activeEvent);
                if (!v && b is CL_ToggleButton t) v = TargetsComputer(t.onEvent) || TargetsComputer(t.offEvent);
            }
            _localOnly[key] = v;
            return v;
        }

        private static bool TargetsComputer(UnityEventBase ev)
        {
            if (ev == null) return false;
            int n = ev.GetPersistentEventCount();
            for (int i = 0; i < n; i++)
            {
                var t = ev.GetPersistentTarget(i);
                if (t is OS_Computer_Interface || t is OS_Manager) return true;
            }
            return false;
        }

        internal static bool AtComputer()
        {
            var os = OS_Manager.activeComputer;
            return os != null && os.gameObject.activeInHierarchy;
        }

        internal static void PurchaseStep(object sequence)
        {
            _stepping = true;
            if (ReferenceEquals(_purchase, sequence)) return;
            _purchase = sequence;
            _page = AccessTools.Field(sequence.GetType(), "<>4__this")?.GetValue(sequence) as App_PerkPage;
            _owed = true;
        }

        internal static void PurchaseStepped(bool more)
        {
            _stepping = false;
            if (!more) { _page = null; _owed = false; }
        }

        internal static void PerkAdded() { if (_stepping) _owed = false; }

        internal static void Leave()
        {
            var os = OS_Manager.activeComputer;
            if (os == null || os.worldInterface == null) return;
            CtLog.Info($"[Computer] taking the local player off computer '{os.worldInterface.computerID}'");
            try
            {
                Step("loading message", () => FinishLoading(os));
                Step("perk purchase", () => FinishPurchase(os));
                Step("disks", () => ResetDisks(os));
                Step("windows", () => CloseSequenceWindows(os));
            }
            finally
            {
                os.worldInterface.DeactivateComputer();
                os.gameObject.SetActive(false);
            }
        }

        private static void Step(string what, Action body)
        {
            try { body(); }
            catch (Exception e) { CtLog.Error($"[Computer] leaving: {what}", e); }
        }

        private static void FinishLoading(OS_Manager os)
        {
            foreach (var m in os.GetComponentsInChildren<Message_Loading>()) m.gameObject.SetActive(false);
        }

        private static void FinishPurchase(OS_Manager os)
        {
            var page = _page;
            if (page == null || Economy.PerkComputers.PageOs(page) != os) return;
            var player = ENT_Player.playerObject;
            var card = SelectedCard(page);
            if (_owed && card != null && card.perk != null)
            {
                CtLog.Info($"[Computer] giving the paid perk {card.perk.id} before leaving");
                player.AddPerk(UnityEngine.Object.Instantiate(card.perk));
                os.worldInterface.GetEventController()?.PlayEvent(page.perkPageType == App_PerkPage.PerkPageType.unstable ? "buy-perk" : "injector-plunge");
            }
            _page = null;
            _owed = false;
            page.StopAllCoroutines();
            player.StopInteractWhitelist();
            foreach (var hand in player.hands) hand.SetLocked(false);
            var lever = os.worldInterface.lever;
            if (lever != null)
            {
                lever.SetInteractable(false);
                if (lever.state) lever.SetState(false);
            }
            CL_UIManager.instance.SetVignetteTarget("bloodied", 0f);
        }

        private static void ResetDisks(OS_Manager os)
        {
            var disks = os.GetDiskController();
            if (disks == null || !LoadingDisks(disks)) return;
            LoadingDisks(disks) = false;
            disks.newDiskLoaded = true;
        }

        private static void CloseSequenceWindows(OS_Manager os)
        {
            foreach (var save in os.GetComponentsInChildren<App_SavePage>(true))
            {
                if (!SaveBusy(save)) continue;
                save.StopAllCoroutines();
                SaveBusy(save) = false;
            }
            foreach (var a in new List<OS_Manager.Application>(os.apps))
                if (a.app != null && (a.id.EndsWith("-purchase") || a.id.EndsWith("-scanFinish"))) os.QuitAppWindow(a.app, a.id);
        }

        public static string Describe() => $"computers localOnlyPresses={LocalPresses} known={_localOnly.Count}";
    }

    [HarmonyPatch]
    internal static class Patch_App_PerkPage_PurchaseSteps
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.EnumeratorMoveNext(AccessTools.Method(typeof(App_PerkPage), "StandardPurchaseSequence"));
            yield return AccessTools.EnumeratorMoveNext(AccessTools.Method(typeof(App_PerkPage), "UnstablePurchaseSequence"));
        }

        private static void Prefix(object __instance) => Computers.PurchaseStep(__instance);
        private static Exception Finalizer(bool __result, Exception __exception) { Computers.PurchaseStepped(__result && __exception == null); return __exception; }
    }

    [HarmonyPatch(typeof(ENT_Player), nameof(ENT_Player.AddPerk))]
    internal static class Patch_ENT_Player_AddPerk_Paid
    {
        private static void Postfix() => Computers.PerkAdded();
    }
}
