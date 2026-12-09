using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    public static class Machines
    {
        private static readonly AccessTools.FieldRef<ENV_VendingMachine, UT_AudioClipHandler> VendClips =
            AccessTools.FieldRefAccess<ENV_VendingMachine, UT_AudioClipHandler>("clipHandler");
        private static readonly System.Reflection.FieldInfo VendBlocked = AccessTools.Field(typeof(ENV_VendingMachine), "isBlocked");

        private static readonly HashSet<Component> _hooked = new HashSet<Component>();
        public static int Sent, Applied;

        public static void Init() => Net.On<MachineFx>(OnFx);

        public static void PruneHooked() => _hooked.RemoveWhere(c => c == null);

        public static void OnLevelIndexed(ushort level, Transform root)
        {
            if (!Net.IsHost || root == null) return;
            foreach (var rc in root.GetComponentsInChildren<ENV_Recycler>(true)) HookRecycler(rc);
            foreach (var b in root.GetComponentsInChildren<ENV_Barterer>(true)) HookBarterer(b);
        }


        private static void HookRecycler(ENV_Recycler rc)
        {
            if (rc == null || !_hooked.Add(rc)) return;
            rc.recycleEvent?.AddListener(() => Send(rc, MachineFxKind.RecyclerRecycle, -1));
            rc.cashEvent?.AddListener(() => Send(rc, MachineFxKind.RecyclerCash, 0));
            if (rc.recycleEvents == null) return;
            for (int i = 0; i < rc.recycleEvents.Count && i < 64; i++)
            {
                int idx = i;
                rc.recycleEvents[i]?.recycleUnityEvent?.AddListener(() => Send(rc, MachineFxKind.RecyclerRecycle, idx));
            }
        }

        private static void HookBarterer(ENV_Barterer b)
        {
            if (b == null || !_hooked.Add(b)) return;
            b.eventOnPurchaseSuccess?.AddListener(_ => Send(b, MachineFxKind.BarterSuccess, 0));
            b.eventOnPurchaseFailure?.AddListener(() => Send(b, MachineFxKind.BarterFailure, 0));
        }

        private static void Send(Component c, MachineFxKind kind, int arg)
        {
            if (!Net.IsHost || c == null || !StaticIds.TryGet(c.transform, out var id) || !id.IsStatic) return;
            Sent++;
            Net.Send(new MachineFx { Id = id, Kind = kind, Arg = arg }, Target.Others);
        }

        internal static int PredictVend(ENV_VendingMachine vm, int i, bool force)
        {
            if (!Net.IsHost || force || vm == null || vm.buttons == null || i < 0 || i >= vm.buttons.Length) return -1;
            bool blocked = false;
            try { blocked = VendBlocked != null && (bool)VendBlocked.GetValue(vm); } catch { }
            if (Devices.Dead(vm) || blocked) return (int)MachineFxKind.VendBroken;
            var bt = vm.buttons[i];
            if (bt == null || !bt.available || bt.purchase == null || bt.purchase.price > CL_GameManager.GetRoaches()) return (int)MachineFxKind.VendDeny;
            return (int)MachineFxKind.VendApprove;
        }

        internal static void AfterVend(ENV_VendingMachine vm, int predicted)
        {
            if (predicted >= 0) Send(vm, (MachineFxKind)predicted, 0);
        }


        private static void OnFx(MachineFx m, MessageContext ctx)
        {
            if (Net.IsHost || !ctx.FromHost || !StaticIds.TryResolve(m.Id, out var t) || t == null) return;
            if (!t.gameObject.activeInHierarchy) return;
            using (InteractScope.Apply())
            {
                try
                {
                    switch (m.Kind)
                    {
                        case MachineFxKind.RecyclerRecycle:
                        {
                            var rc = t.GetComponent<ENV_Recycler>();
                            if (rc == null) return;
                            if (m.Arg < 0) rc.recycleEvent?.Invoke();
                            else if (rc.recycleEvents != null && m.Arg < rc.recycleEvents.Count) rc.recycleEvents[m.Arg]?.recycleUnityEvent?.Invoke();
                            break;
                        }
                        case MachineFxKind.RecyclerCash:
                            t.GetComponent<ENV_Recycler>()?.cashEvent?.Invoke();
                            break;
                        case MachineFxKind.BarterSuccess:
                            t.GetComponent<ENV_Barterer>()?.eventOnPurchaseSuccess?.Invoke(new List<Item_Object>());
                            break;
                        case MachineFxKind.BarterFailure:
                            t.GetComponent<ENV_Barterer>()?.eventOnPurchaseFailure?.Invoke();
                            break;
                        case MachineFxKind.VendApprove:
                        case MachineFxKind.VendDeny:
                        case MachineFxKind.VendBroken:
                        {
                            var vm = t.GetComponent<ENV_VendingMachine>();
                            var clips = vm != null ? VendClips(vm) : null;
                            if (clips == null) return;
                            clips.PlaySound(m.Kind == MachineFxKind.VendApprove ? "vending:approve" : m.Kind == MachineFxKind.VendDeny ? "vending:deny" : "vending:broken");
                            break;
                        }
                    }
                    Applied++;
                }
                catch (Exception e) { CtLog.Warn($"[Machines] fx {m.Kind}: {e.Message}"); }
            }
        }

        public static string Describe() => $"machine fx sent={Sent} applied={Applied}";
    }
}
