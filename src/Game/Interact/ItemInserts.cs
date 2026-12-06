using System;
using System.Collections;
using System.Reflection;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Events;

namespace ClimbTogether.Game.Interact
{
    public static class ItemInserts
    {
        public enum Kind : byte { Interactor = 0, Insertable = 1, Recharger = 2 }

        public static int Sent, Applied, Denied, CallsRun, CallsSkipped;
        private static readonly AccessTools.FieldRef<UT_ItemRecharger, int> RechargerUses = AccessTools.FieldRefAccess<UT_ItemRecharger, int>("currentUses");
        private static readonly MethodInfo DisableObject = AccessTools.Method(typeof(UT_ItemInteractor), "DisableObject");

        public static void Init() => Net.On<ItemInsertMsg>(OnMsg);


        internal static bool InteractorWouldFire(UT_ItemInteractor ii, Clickable.InteractionInfo info)
        {
            var hi = info?.hand?.GetHandItem();
            if (hi == null) return false;
            var item = hi.item;
            if (item == null) return true;
            if (ii.allowBlockedInteraction)
            {
                if (ii.interactWhiteList != null && ii.interactWhiteList.Count > 0 && !item.HasTagInList(ii.interactWhiteList)) return false;
                if (ii.interactBlockList != null && ii.interactBlockList.Count > 0 && item.HasTagInList(ii.interactBlockList)) return false;
            }
            return hi.CanDrop();
        }

        internal static void Report(Component c, Kind kind)
        {
            if (!Net.Active || Net.Suppressed || c == null) return;
            if (!InteractScope.TryGetId(c, out var id) || !id.IsStatic) return;
            Sent++;
            Net.Send(new ItemInsertMsg { Id = id, Kind = kind }, Net.IsHost ? Target.Others : Target.Host);
            CtLog.Info($"[Inserts] local {kind} use of '{c.name}' ({id}) {(Net.IsHost ? "broadcast" : "sent to the host")}");
        }


        private static void OnMsg(ItemInsertMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal) return;
            if (Net.IsClient && !ctx.FromHost) return;
            Component c = m.Kind == Kind.Interactor ? (Component)InteractScope.Resolve<UT_ItemInteractor>(m.Id)
                        : m.Kind == Kind.Insertable ? InteractScope.Resolve<UT_InsertableItem>(m.Id)
                        : m.Kind == Kind.Recharger ? InteractScope.Resolve<UT_ItemRecharger>(m.Id) : null;
            if (c == null) return;
            if (Net.IsHost)
            {
                if (!InteractScope.InRange(ctx.Sender, c.transform.position, 20f) || !Usable(c)) { Denied++; CtLog.Info($"[Inserts] {m.Kind} use of '{c.name}' by #{ctx.Sender} refused"); return; }
            }
            Apply(c, m.Kind);
            if (Net.IsHost) Net.Send(m, Target.AllExcept(ctx.Sender));
            CtLog.Info($"[Inserts] {m.Kind} use of '{c.name}' by #{(Net.IsHost ? ctx.Sender : (byte)0)} applied here");
        }

        private static bool Usable(Component c)
        {
            switch (c)
            {
                case UT_ItemInteractor ii: return ii.gameObject.activeInHierarchy;
                case UT_InsertableItem ins: return ins.active;
                case UT_ItemRecharger rc: return rc.active && rc.CanRecharge();
            }
            return false;
        }

        private static void Apply(Component c, Kind kind)
        {
            Applied++;
            using (InteractScope.Apply())
            {
                try
                {
                    switch (c)
                    {
                        case UT_ItemInteractor ii:
                            RunStaticCalls(ii.interactEvent);
                            if (ii.disableOnInteract) DisableObject?.Invoke(ii, null);
                            break;
                        case UT_InsertableItem ins:
                            ins.Interact();
                            break;
                        case UT_ItemRecharger rc:
                            RechargerUses(rc)++;
                            rc.rechargeEvent?.Invoke();
                            break;
                    }
                }
                catch (Exception e) { CtLog.Warn($"[Inserts] apply {kind} '{c.name}': {e.Message}"); }
            }
        }


        internal static void RunStaticCalls(UnityEventBase ev)
        {
            foreach (var call in UnityEventCalls.Calls(ev))
            {
                var target = call.Target;
                string name = call.Method;
                int mode = call.Mode;
                if (target == null || string.IsNullOrEmpty(name) || call.State == 0 || mode == 0) { CallsSkipped++; continue; }
                object arg = null; Type pt = null;
                switch (mode)
                {
                    case 1: break;
                    case 2: arg = call.ObjectArg; pt = arg?.GetType() ?? typeof(UnityEngine.Object); break;
                    case 3: arg = call.IntArg; pt = typeof(int); break;
                    case 4: arg = call.FloatArg; pt = typeof(float); break;
                    case 5: arg = call.StringArg; pt = typeof(string); break;
                    case 6: arg = call.BoolArg; pt = typeof(bool); break;
                    default: CallsSkipped++; continue;
                }
                MethodInfo mi = Find(target.GetType(), name, pt);
                if (mi == null) { CallsSkipped++; continue; }
                try { mi.Invoke(target, pt == null ? null : new[] { arg }); CallsRun++; }
                catch (Exception e) { CtLog.Debug($"[Inserts] {target.name}.{name}: {(e.InnerException ?? e).Message}"); }
            }
        }

        private static MethodInfo Find(Type t, string name, Type param)
        {
            for (var x = t; x != null; x = x.BaseType)
                foreach (var m in x.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (m.Name != name) continue;
                    var ps = m.GetParameters();
                    if (param == null ? ps.Length == 0 : ps.Length == 1 && ps[0].ParameterType.IsAssignableFrom(param)) return m;
                }
            return null;
        }

        public static string Describe() => $"inserts sent {Sent} applied {Applied} denied {Denied} calls {CallsRun} skipped {CallsSkipped}";
    }

    [NetMessage(MsgIds.InteractBase + 62, RateLimit = 10)]
    public struct ItemInsertMsg : INetMessage
    {
        public NetId Id; public ItemInserts.Kind Kind;
        public void Write(BitWriter w) { Id.Write(w); w.WriteByte((byte)Kind); }
        public void Read(BitReader r) { Id = NetId.Read(r); Kind = (ItemInserts.Kind)r.ReadByte(); }
    }

    public sealed class ItemInsertsModule : CtModule
    {
        public override string Name => "ItemInserts";
        public override int Order => 36;
        public override void Init() => ItemInserts.Init();
    }

    [HarmonyPatch(typeof(UT_ItemInteractor), nameof(UT_ItemInteractor.Interact), new[] { typeof(Clickable.InteractionInfo) })]
    internal static class ItemInserts_Interactor
    {
        private static void Prefix(UT_ItemInteractor __instance, Clickable.InteractionInfo __0, out bool __state)
        {
            __state = Net.Active && !Net.Suppressed && ItemInserts.InteractorWouldFire(__instance, __0);
            if (__state && Net.IsClient) InteractScope.EnterMirror();
        }

        private static Exception Finalizer(UT_ItemInteractor __instance, bool __state, Exception __exception)
        {
            if (!__state) return __exception;
            if (Net.IsClient) InteractScope.ExitMirror();
            if (__exception == null) ItemInserts.Report(__instance, ItemInserts.Kind.Interactor);
            return __exception;
        }
    }

    [HarmonyPatch]
    internal static class ItemInserts_Insertable
    {
        private static System.Collections.Generic.IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(UT_InsertableItem), nameof(UT_InsertableItem.Interact), Type.EmptyTypes);
            yield return AccessTools.Method(typeof(UT_InsertableItem), nameof(UT_InsertableItem.Interact), new[] { typeof(Clickable.InteractionInfo) });
        }

        private static void Prefix(out bool __state)
        {
            __state = Net.Active && !Net.Suppressed;
            if (__state && Net.IsClient) InteractScope.EnterMirror();
        }

        private static Exception Finalizer(UT_InsertableItem __instance, bool __state, Exception __exception)
        {
            if (!__state) return __exception;
            if (Net.IsClient) InteractScope.ExitMirror();
            if (__exception == null) ItemInserts.Report(__instance, ItemInserts.Kind.Insertable);
            return __exception;
        }
    }

    [HarmonyPatch(typeof(UT_ItemRecharger), "Recharge")]
    internal static class ItemInserts_Recharger
    {
        private static void Prefix(UT_ItemRecharger __instance, out bool __state) => __state = Net.Active && !Net.Suppressed && __instance.CanRecharge();

        private static Exception Finalizer(UT_ItemRecharger __instance, bool __state, Exception __exception)
        {
            if (__state && __exception == null) ItemInserts.Report(__instance, ItemInserts.Kind.Recharger);
            return __exception;
        }
    }
}
