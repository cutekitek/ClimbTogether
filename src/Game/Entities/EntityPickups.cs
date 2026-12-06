using System;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    public static class EntityPickups
    {
        public static int TakenSent, TakenApplied, TakenRejected, BatteriesForwarded, BatteriesApplied;

        public static bool OnLocalPickup(Item_Object drop)
        {
            if (!Net.Active || Net.Suppressed || drop == null) return false;
            var ge = drop.GetComponent<GameEntity>();
            var net = EntityNet.Of(ge);
            if (net == null || !net.IsRegistered) return false;
            TakenSent++;
            if (Interact.Items.FixesOn && !net.HasAuthority) net.TakenLocally = true;
            CtLog.Info($"[Entities] picked up denizen {net.name} {net.Id} as an item");
            Net.Send(new EntityTakenMsg { Id = net.Id }, Net.IsHost ? Target.Others : Target.Host, Delivery.Reliable);
            return true;
        }

        public static void OnLocalConsumed(GameEntity ge)
        {
            if (!Net.Active || Net.Suppressed || ge == null) return;
            var net = EntityNet.Of(ge);
            if (net == null || !net.IsRegistered) return;
            TakenSent++;
            CtLog.Info($"[Entities] denizen item {net.name} {net.Id} consumed here");
            Net.Send(new EntityTakenMsg { Id = net.Id }, Net.IsHost ? Target.Others : Target.Host, Delivery.Reliable);
        }

        internal static void OnTakenMsg(EntityTakenMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal) return;
            if (!Replicator.TryGet(m.Id, out var o) || !(o is EntityNet net) || net.Entity == null) { TakenRejected++; return; }
            var go = net.Entity.gameObject;
            if (Net.IsHost)
            {
                var sender = PlayerRegistry.Get(ctx.Sender);
                if (!go.activeInHierarchy || sender == null || Vector3.Distance(sender.Position, go.transform.position) > 12f)
                {
                    TakenRejected++;
                    CtLog.Debug($"[Entities] pickup of {net.name} by #{ctx.Sender} rejected");
                    return;
                }
                Hide(net, ctx.Sender);
                Net.Send(new EntityTakenMsg { Id = m.Id }, Target.Others, Delivery.Reliable);
                return;
            }
            if (!ctx.FromHost) return;
            var io = go.GetComponent<Item_Object>();
            if (Interact.Items.FixesOn && (net.TakenLocally || (io != null && io.itemData != null && io.itemData.inventory != null)))
            {
                CtLog.Info($"[Entities] denizen {net.name} {net.Id}: host confirmed our pickup (kept, not hidden)");
                return;
            }
            Hide(net, ctx.Sender);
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
            $"denizen pickups sent {TakenSent} applied {TakenApplied} rejected {TakenRejected} | gantry batteries fwd {BatteriesForwarded} applied {BatteriesApplied}";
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
