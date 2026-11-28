using System;
using System.Collections;
using System.Reflection;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Events;

namespace ClimbTogether.Game.Interact
{
    /// <summary>
    /// "Use the held item on this" clickables, which were local only (interactables audit, docs/analysis/09):
    /// <list type="bullet">
    /// <item><b>UT_ItemInteractor</b> (187 in 101 level prefabs: battery / fuse / key sockets, lockers, the Mother):
    /// interactEvent → UT_PlayEvents, GameObject.SetActive, CL_HoldLever.SetInteractable / SetLocked, sounds. A client's
    /// insert enabled a lever only on that client, and the host then refused the lever pull (not interactable there).</item>
    /// <item><b>UT_InsertableItem</b> (47 in 25): activeEvent → SetActive, UT_Timer.Play, UT_EventController.PlayEvent,
    /// SetInteractable(false).</item>
    /// <item><b>UT_ItemRecharger</b> (60 in 22, break-room rechargers): rechargeEvent is visual, but <c>currentUses</c> is a
    /// shared limit that every machine counted separately.</item>
    /// </list>
    /// The inserting player's machine runs vanilla (its held item is consumed / dropped there; a dropped item is a world
    /// item handled by Items). It reports the use; the host validates (object, range, still usable), runs the WORLD side
    /// of the chain and relays it; other clients run the same world side. The world side is the event's persistent calls
    /// with static arguments; calls that take the inserted Item as a dynamic argument (ENV_EquipmentLocker.StashItem,
    /// DEN_Mother.GrabItem: per-player by design) are skipped on the other machines. On the inserting client the chain
    /// runs as a mirror (InteractScope), like a button press.
    /// Not covered: floppies (UT_InsertableFloppy / ATM payout, OS_FloppyReader → per-player computers), see doc 09.
    /// </summary>
    public static class ItemInserts
    {
        public enum Kind : byte { Interactor = 0, Insertable = 1, Recharger = 2 }

        public static int Sent, Applied, Denied, CallsRun, CallsSkipped;
        private static readonly AccessTools.FieldRef<UT_ItemRecharger, int> RechargerUses = AccessTools.FieldRefAccess<UT_ItemRecharger, int>("currentUses");
        private static readonly MethodInfo DisableObject = AccessTools.Method(typeof(UT_ItemInteractor), "DisableObject");

        public static void Init() => Net.On<ItemInsertMsg>(OnMsg);

        // ------------------------------------------------------------------ local use

        /// <summary>Vanilla UT_ItemInteractor.Interact reaches interactEvent (not blocked, item droppable).</summary>
        internal static bool InteractorWouldFire(UT_ItemInteractor ii, Clickable.InteractionInfo info)
        {
            var hi = info?.hand?.GetHandItem();
            if (hi == null) return false;            // vanilla throws there
            var item = hi.item;
            if (item == null) return true;
            if (ii.allowBlockedInteraction)
            {
                if (ii.interactWhiteList != null && ii.interactWhiteList.Count > 0 && !item.HasTagInList(ii.interactWhiteList)) return false;
                if (ii.interactBlockList != null && ii.interactBlockList.Count > 0 && item.HasTagInList(ii.interactBlockList)) return false;
            }
            return hi.CanDrop();
        }

        /// <summary>A local player's use ran here: report it (client → host) or broadcast it (host → clients).</summary>
        internal static void Report(Component c, Kind kind)
        {
            if (!Net.Active || Net.Suppressed || c == null) return;
            if (!InteractScope.TryGetId(c, out var id) || !id.IsStatic) return;
            Sent++;
            Net.Send(new ItemInsertMsg { Id = id, Kind = kind }, Net.IsHost ? Target.Others : Target.Host);
            CtLog.Info($"[Inserts] local {kind} use of '{c.name}' ({id}) {(Net.IsHost ? "broadcast" : "sent to the host")}");
        }

        // ------------------------------------------------------------------ remote use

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
                            ins.Interact();     // activeEvent + interactEvent("") + hasBeenPressed: no item involved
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

        // ------------------------------------------------------------------ persistent calls with static arguments

        private static FieldInfo _fCalls, _fList, _fTarget, _fMethod, _fMode, _fArgs, _fState, _fObj, _fInt, _fFloat, _fString, _fBool;

        /// <summary>
        /// Invokes every enabled persistent call of <paramref name="ev"/> whose argument is static (void, object, int,
        /// float, string, bool). Calls bound to the event's dynamic argument are skipped. Each call is isolated.
        /// </summary>
        internal static void RunStaticCalls(UnityEventBase ev)
        {
            if (ev == null) return;
            if (_fCalls == null) _fCalls = AccessTools.Field(typeof(UnityEventBase), "m_PersistentCalls");
            var group = _fCalls?.GetValue(ev);
            if (group == null) return;
            if (_fList == null) _fList = AccessTools.Field(group.GetType(), "m_Calls");
            if (!(_fList?.GetValue(group) is IList calls)) return;
            foreach (var call in calls)
            {
                if (call == null) continue;
                if (_fTarget == null)
                {
                    var ct = call.GetType();
                    _fTarget = AccessTools.Field(ct, "m_Target"); _fMethod = AccessTools.Field(ct, "m_MethodName");
                    _fMode = AccessTools.Field(ct, "m_Mode"); _fArgs = AccessTools.Field(ct, "m_Arguments"); _fState = AccessTools.Field(ct, "m_CallState");
                }
                var target = _fTarget.GetValue(call) as UnityEngine.Object;
                string name = _fMethod.GetValue(call) as string;
                int mode = Convert.ToInt32(_fMode.GetValue(call));
                int state = Convert.ToInt32(_fState.GetValue(call));
                if (target == null || string.IsNullOrEmpty(name) || state == 0 || mode == 0) { CallsSkipped++; continue; }
                var args = _fArgs.GetValue(call);
                if (_fObj == null && args != null)
                {
                    var at = args.GetType();
                    _fObj = AccessTools.Field(at, "m_ObjectArgument"); _fInt = AccessTools.Field(at, "m_IntArgument");
                    _fFloat = AccessTools.Field(at, "m_FloatArgument"); _fString = AccessTools.Field(at, "m_StringArgument"); _fBool = AccessTools.Field(at, "m_BoolArgument");
                }
                object arg = null; Type pt = null;
                switch (mode)
                {
                    case 1: break;
                    case 2: arg = _fObj.GetValue(args); pt = arg?.GetType() ?? typeof(UnityEngine.Object); break;
                    case 3: arg = _fInt.GetValue(args); pt = typeof(int); break;
                    case 4: arg = _fFloat.GetValue(args); pt = typeof(float); break;
                    case 5: arg = _fString.GetValue(args); pt = typeof(string); break;
                    case 6: arg = _fBool.GetValue(args); pt = typeof(bool); break;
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

    /// <summary>Client → host (validated, applied, relayed); host → clients: a player used a held item on a static insert.</summary>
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
