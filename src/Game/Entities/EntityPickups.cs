using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    public static class EntityPickups
    {
        public static int TakenSent, TakenApplied, TakenRejected, TakenRolledBack, BatteriesForwarded, BatteriesApplied;

        private static readonly Dictionary<uint, byte> _takenBy = new Dictionary<uint, byte>();
        private static readonly HashSet<uint> _pendingHide = new HashSet<uint>();
        private static readonly System.Reflection.MethodInfo ClearItemFromInventory = AccessTools.Method(typeof(Inventory), "ClearItemFromInventory");

        internal static void Clear() { _takenBy.Clear(); _pendingHide.Clear(); }

        private static readonly List<uint> _gone = new List<uint>();

        internal static void ForgetLevel(ushort level)
        {
            ushort key = NetId.LevelInstanceKey(level);
            _gone.Clear();
            foreach (var id in _takenBy.Keys) if (new NetId(id).LevelInstance == key) _gone.Add(id);
            foreach (var id in _gone) _takenBy.Remove(id);
            _gone.Clear();
        }

        internal static void WriteJoin(BitWriter w)
        {
            w.WriteVarUInt((uint)_takenBy.Count);
            foreach (var id in _takenBy.Keys) w.WriteVarUInt(id);
        }

        internal static void ReadJoin(BitReader r)
        {
            uint n = r.ReadVarUInt();
            if (n > 100000) { r.MarkOverflow(); return; }
            for (uint i = 0; i < n && !r.Overflow; i++)
            {
                var id = new NetId(r.ReadVarUInt());
                if (Replicator.TryGet(id, out var o) && o is EntityNet net) { if (!net.TakenLocally && net.Entity != null) Hide(net, NetConst.InvalidPeer); }
                else _pendingHide.Add(id.Value);
            }
        }

        internal static void OnRegistered(EntityNet net)
        {
            if (Net.IsHost || _pendingHide.Count == 0 || net == null || !_pendingHide.Remove(net.Id.Value) || net.TakenLocally || net.Entity == null) return;
            Hide(net, NetConst.InvalidPeer);
        }

        public static bool OnLocalPickup(Item_Object drop)
        {
            if (!Net.Active || Net.Suppressed || drop == null) return false;
            var ge = drop.GetComponent<GameEntity>();
            var net = EntityNet.Of(ge);
            if (net == null || !net.IsRegistered) return false;
            TakenSent++;
            if (Interact.Items.FixesOn && !net.HasAuthority) net.TakenLocally = true;
            CtLog.Info($"[Entities] picked up denizen {net.name} {net.Id} as an item");
            if (Net.IsHost) _takenBy[net.Id.Value] = Net.LocalPeer;
            Net.Send(new EntityTakenMsg { Id = net.Id, Picker = Net.LocalPeer }, Net.IsHost ? Target.Others : Target.Host, Delivery.Reliable);
            return true;
        }

        public static void OnLocalConsumed(GameEntity ge)
        {
            if (!Net.Active || Net.Suppressed || ge == null) return;
            var net = EntityNet.Of(ge);
            if (net == null || !net.IsRegistered) return;
            TakenSent++;
            CtLog.Info($"[Entities] denizen item {net.name} {net.Id} consumed here");
            if (Net.IsHost) _takenBy[net.Id.Value] = Net.LocalPeer;
            Net.Send(new EntityTakenMsg { Id = net.Id, Picker = Net.LocalPeer }, Net.IsHost ? Target.Others : Target.Host, Delivery.Reliable);
        }

        internal static void OnTakenMsg(EntityTakenMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal) return;
            if (!Replicator.TryGet(m.Id, out var o) || !(o is EntityNet net) || net.Entity == null) { TakenRejected++; return; }
            var go = net.Entity.gameObject;
            if (Net.IsHost)
            {
                var sender = PlayerRegistry.Get(ctx.Sender);
                if (_takenBy.TryGetValue(m.Id.Value, out byte taker) && taker != ctx.Sender)
                {
                    TakenRejected++;
                    CtLog.Info($"[Entities] pickup of {net.name} by #{ctx.Sender} rejected: #{taker} took it first");
                    Net.Send(new EntityTakenMsg { Id = m.Id, Picker = taker }, Target.ToPeer(ctx.Sender), Delivery.Reliable);
                    return;
                }
                if (!go.activeInHierarchy || sender == null || Vector3.Distance(sender.Position, go.transform.position) > 12f)
                {
                    TakenRejected++;
                    CtLog.Debug($"[Entities] pickup of {net.name} by #{ctx.Sender} rejected");
                    return;
                }
                _takenBy[m.Id.Value] = ctx.Sender;
                Hide(net, ctx.Sender);
                Net.Send(new EntityTakenMsg { Id = m.Id, Picker = ctx.Sender }, Target.Others, Delivery.Reliable);
                return;
            }
            if (!ctx.FromHost) return;
            var io = go.GetComponent<Item_Object>();
            bool mine = net.TakenLocally || (io != null && io.itemData != null && io.itemData.inventory != null);
            if (Interact.Items.FixesOn && mine)
            {
                if (m.Picker == Net.LocalPeer || m.Picker == NetConst.InvalidPeer)
                {
                    CtLog.Info($"[Entities] denizen {net.name} {net.Id}: host confirmed our pickup (kept, not hidden)");
                    return;
                }
                RollBack(net, io, m.Picker);
                return;
            }
            Hide(net, m.Picker);
        }

        private static void RollBack(EntityNet net, Item_Object io, byte winner)
        {
            TakenRolledBack++;
            CtLog.Info($"[Entities] denizen {net.name} {net.Id}: #{winner} picked it up first, our copy is dropped");
            net.TakenLocally = false;
            var item = io != null ? io.itemData : null;
            var inv = Inventory.instance;
            using (Net.Suppress())
            {
                try
                {
                    if (inv != null && item != null && item.inventory != null)
                    {
                        bool inHand = false;
                        foreach (var h in inv.itemHands) if (h != null && h.currentItem == item) inHand = true;
                        if (inHand) inv.ClearItemFromHand(item);
                        else ClearItemFromInventory?.Invoke(inv, new object[] { item });
                        inv.bagItems.Remove(item);
                        item.inventory = null;
                        item.Destroy(false);
                    }
                }
                catch (Exception e) { CtLog.Warn("[Entities] denizen pickup rollback: " + e.Message); }
                if (net.Entity != null) UnityEngine.Object.Destroy(net.Entity.gameObject);
            }
        }

        private static void Hide(EntityNet net, byte by)
        {
            TakenApplied++;
            CtLog.Info($"[Entities] denizen {net.name} {net.Id} was picked up by #{by}: hidden here");
            using (Net.Suppress()) net.Entity.gameObject.SetActive(false);
        }


        internal static void OnBatteryMsg(GantryBatteryMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal || !Net.IsHost) return;
            if (!Replicator.TryGet(m.Id, out var o) || !(o is EntityNet net) || !net.HasAuthority || !(net.Entity is DEN_GantryTurret g)) return;
            var sender = PlayerRegistry.Get(ctx.Sender);
            if (sender == null || !sender.Alive || Vector3.Distance(sender.Position, g.transform.position) > 30f) return;
            BatteriesApplied++;
            CtLog.Info($"[Entities] gantry {g.name}: #{ctx.Sender} pulled a powercell");
            try { using (Net.Suppress()) g.OnRemoveBattery(); }
            catch (Exception e) { CtLog.Warn("[Entities] gantry battery: " + e.Message); }
        }


        private static readonly AccessTools.FieldRef<DEN_Strider, float> StriderSpeed = AccessTools.FieldRefAccess<DEN_Strider, float>("speed");
        private static readonly AccessTools.FieldRef<DEN_Strider, Animator> StriderAnimator = AccessTools.FieldRefAccess<DEN_Strider, Animator>("animator");

        internal static void StriderAnim(DEN_Strider s, Vector3 vel)
        {
            float sp = StriderSpeed(s);
            float v = vel.magnitude;
            var anim = StriderAnimator(s);
            if (anim == null) return;
            anim.SetBool("walking", v > 0.1f);
            anim.SetFloat("walkspeed", sp > 0f ? Mathf.Clamp01(v / sp) : 0f);
        }

        public static string Describe() =>
            $"denizen pickups sent {TakenSent} applied {TakenApplied} rejected {TakenRejected} rolled back {TakenRolledBack} | gantry batteries fwd {BatteriesForwarded} applied {BatteriesApplied}";
    }

    [HarmonyPatch]
    internal static class EntityPickupPatches
    {
        [HarmonyPatch(typeof(DEN_GantryTurret), nameof(DEN_GantryTurret.OnRemoveBattery))]
        [HarmonyPrefix]
        private static bool BatteryPrefix(DEN_GantryTurret __instance)
        {
            if (!Net.Active || Net.Suppressed || !EntityNet.IsPuppet(__instance)) return true;
            var net = EntityNet.Of(__instance);
            if (net != null && net.IsRegistered)
            {
                Net.Send(new GantryBatteryMsg { Id = net.Id }, Target.ToPeer(net.Authority), Delivery.Reliable);
                EntityPickups.BatteriesForwarded++;
                CtLog.Info($"[Entities] gantry {__instance.name}: powercell pulled here, forwarded to #{net.Authority}");
            }
            return false;
        }
    }
}
