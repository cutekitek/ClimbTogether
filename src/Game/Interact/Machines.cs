using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    /// <summary>
    /// Effects of host-simulated machines, replayed on clients (<see cref="MachineFx"/>):
    /// <list type="bullet">
    /// <item><b>ENV_Recycler</b>: its Update (item destruction, roach payout, bouncing) only runs on the host, so clients
    /// never saw its processing effects. The host listens to recycleEvent (each recycled item / damaged entity), the
    /// tag-specific recycleEvents and cashEvent (payout) and clients invoke the same UnityEvents (particles, sounds,
    /// animators) inside an apply scope, so world effects in those chains stay with the host.</item>
    /// <item><b>ENV_Barterer</b> (bazaar counter): TryPurchase runs on the host; success / failure events (trader
    /// accept / deny animation and voice) are replayed. Clients get an empty sold list: the sold items themselves are
    /// replicated (canPickup off, then destroyed by the host's sweep).</item>
    /// <item><b>ENV_VendingMachine</b>: a client's purchase is executed on the host; approve / deny / broken sounds
    /// are replayed.</item>
    /// </list>
    /// Host listeners are runtime (non-persistent) listeners added when a level is indexed.
    /// </summary>
    public static class Machines
    {
        private static readonly AccessTools.FieldRef<ENV_VendingMachine, UT_AudioClipHandler> VendClips =
            AccessTools.FieldRefAccess<ENV_VendingMachine, UT_AudioClipHandler>("clipHandler");
        private static readonly System.Reflection.FieldInfo VendBlocked = AccessTools.Field(typeof(ENV_VendingMachine), "isBlocked");

        /// <summary>Instances that already carry our host listeners (never cleared: listeners live as long as the object).</summary>
        private static readonly HashSet<int> _hooked = new HashSet<int>();
        public static int Sent, Applied;

        public static void Init() => Net.On<MachineFx>(OnFx);

        public static void OnLevelIndexed(ushort level, Transform root)
        {
            if (!Net.IsHost || root == null) return;
            foreach (var rc in root.GetComponentsInChildren<ENV_Recycler>(true)) HookRecycler(rc);
            foreach (var b in root.GetComponentsInChildren<ENV_Barterer>(true)) HookBarterer(b);
        }

        // ---------------- host ----------------

        private static void HookRecycler(ENV_Recycler rc)
        {
            if (rc == null || !_hooked.Add(rc.GetInstanceID())) return;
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
            if (b == null || !_hooked.Add(b.GetInstanceID())) return;
            b.eventOnPurchaseSuccess?.AddListener(_ => Send(b, MachineFxKind.BarterSuccess, 0));
            b.eventOnPurchaseFailure?.AddListener(() => Send(b, MachineFxKind.BarterFailure, 0));
        }

        private static void Send(Component c, MachineFxKind kind, int arg)
        {
            if (!Net.IsHost || c == null || !StaticIds.TryGet(c.transform, out var id) || !id.IsStatic) return;
            Sent++;
            Net.Send(new MachineFx { Id = id, Kind = kind, Arg = arg }, Target.Others);
        }

        /// <summary>ENV_VendingMachine.Buy prefix (host): which sound the purchase will play. -1 = none / not ours.</summary>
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

        // ---------------- client ----------------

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
