using System;
using System.Collections.Generic;
using ClimbTogether.Game.Interact;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    /// <summary>
    /// Roaches put on a bazaar counter by another player ("beetles placed on the counter by a client wander off").
    /// <para>Vanilla: <c>ENV_Barterer.ScanForItems</c> (every frame, every machine) finds what lies on the counter with an
    /// OverlapBox on its layer mask, and for a roach sets <c>speed = 0, runSpeed = 0.2, canSquish = false,
    /// sightDistance = 0.4</c>: it stays put. A dropped item is on <c>Item.customDropLayer</c> ("Interactable No Collide",
    /// set by <c>Inventory.DropItemIntoWorld</c>); a roach prefab is on "CreaturePassthrough", which the mask does not
    /// contain.</para>
    /// <para>In a session the dropped roach is a replicated world item (NetItem). The other machines build their copy from
    /// the prefab, so it kept "CreaturePassthrough": the host's counter never saw it (nor valued it as payment). One
    /// second after the drop the item settles and its authority returns to the host, whose roach AI then walked it off
    /// the counter at its normal speed, and every other copy followed. Meanwhile the non-authority copies also ran their
    /// own roach AI on top of the replicated pose.</para>
    /// <para>Even with the counter freezing it, the handover broke it: the roach crawls with tiny surface raycasts
    /// (0.02-0.15 m), and the host's copy started from the replicated (quantized) pose without the dropper's surface
    /// contact, so its first AI frame fell 0.37 m through the counter top and then crawled away along its underside.</para>
    /// <para>Fix: (1) the dropper announces the vanilla drop layer of a dropped item whose layer differs from its
    /// prefab's (<see cref="ItemDropLayerMsg"/>) and every copy gets it (root + renderers, like vanilla), so every counter
    /// sees, values and freezes the roach; (2) a roach a client dropped stays simulated by that client (vanilla AI and
    /// counter, exactly as for a local player; the settle handover to the host is postponed while it lies in the
    /// world); (3) a roach that is a replicated item runs its AI only on its authority, the others follow the
    /// replicated pose.</para>
    /// </summary>
    public static class RoachCounter
    {
        public static int LayersSent, LayersApplied, LayersPending, AiSkippedFrames;

        private static readonly Dictionary<NetId, (byte layer, float until)> _pending = new Dictionary<NetId, (byte, float)>();
        /// <summary>Roach items this client dropped and still simulates.</summary>
        private static readonly List<NetItem> _kept = new List<NetItem>();

        public static void Init() => Net.On<ItemDropLayerMsg>(OnLayer);

        internal static void Clear() { _pending.Clear(); _kept.Clear(); }

        /// <summary>Inventory.DropItemIntoWorld postfix (after the item sync announced the drop).</summary>
        internal static void AfterDrop(Inventory inv, Item item)
        {
            if (!Net.Active || Net.Suppressed || item == null || inv != Inventory.instance) return;
            var drop = item.GetDropObject();
            if (drop == null) return;
            var dropped = drop.GetComponent<NetItem>();
            if (!Net.IsHost && dropped != null && dropped.IsRegistered && drop.GetComponent<DEN_Roach>() != null && !_kept.Contains(dropped))
                _kept.Add(dropped);
            int layer = drop.gameObject.layer;
            Item_Object asset = null;
            try { asset = CL_AssetManager.GetItemObjectPrefab(item.prefabName); } catch { }
            if (asset == null || asset.gameObject.layer == layer) return;
            var ni = drop.GetComponent<NetItem>();
            if (ni == null || !ni.IsRegistered) return;
            Net.Send(new ItemDropLayerMsg { Id = ni.Id, Layer = (byte)layer }, Target.Others, Delivery.Reliable);
            LayersSent++;
            CtLog.Info($"[Entities] dropped {drop.name} {ni.Id} on layer {LayerMask.LayerToName(layer)} (prefab: {LayerMask.LayerToName(asset.gameObject.layer)}): announced");
        }

        private static void OnLayer(ItemDropLayerMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal) return;
            if (Replicator.TryGet(m.Id, out var o) && o != null) Apply(o.gameObject, m.Layer, m.Id);
            else { _pending[m.Id] = (m.Layer, Time.time + 10f); LayersPending++; }
        }

        /// <summary>Module Update: layers announced before the item's spawn arrived.</summary>
        internal static void Tick()
        {
            // a roach this client dropped stays simulated here (see the class comment): never hand it to the host
            for (int i = _kept.Count - 1; i >= 0; i--)
            {
                var ni = _kept[i];
                if (ni == null || !ni.IsRegistered || !ni.HasAuthority || !ni.gameObject.activeInHierarchy) { _kept.RemoveAt(i); continue; }
                ni.MarkOwnedNow();
            }
            if (_pending.Count == 0) return;
            List<NetId> done = null;
            foreach (var kv in _pending)
            {
                if (Replicator.TryGet(kv.Key, out var o) && o != null) { Apply(o.gameObject, kv.Value.layer, kv.Key); (done ?? (done = new List<NetId>())).Add(kv.Key); }
                else if (Time.time > kv.Value.until) (done ?? (done = new List<NetId>())).Add(kv.Key);
            }
            if (done != null) foreach (var id in done) _pending.Remove(id);
        }

        private static void Apply(GameObject go, byte layer, NetId id)
        {
            if (go == null || layer > 31) return;
            int scanner = LayerMask.NameToLayer("Scanner");
            go.layer = layer;
            foreach (var r in go.GetComponentsInChildren<Renderer>(true))
                if (r.gameObject.layer != scanner) r.gameObject.layer = layer;   // same as vanilla DropItemIntoWorld
            LayersApplied++;
            CtLog.Info($"[Entities] {go.name} {id}: drop layer {LayerMask.LayerToName(layer)} applied");
        }

        /// <summary>DEN_Roach.Update prefix: a roach that is a replicated item is simulated by its authority only.</summary>
        internal static bool RunsAi(DEN_Roach roach)
        {
            if (!Net.Active || roach == null) return true;
            var ni = roach.GetComponent<NetItem>();
            if (ni == null || !ni.IsRegistered || ni.HasAuthority) return true;
            AiSkippedFrames++;
            return false;
        }

        public static string Describe() => $"drop layers sent {LayersSent} applied {LayersApplied} pending {_pending.Count} kept {_kept.Count} | item-roach AI skipped {AiSkippedFrames} frames";
    }

    [HarmonyPatch]
    internal static class RoachCounterPatches
    {
        [HarmonyPatch(typeof(Inventory), nameof(Inventory.DropItemIntoWorld))]
        [HarmonyPostfix]
        [HarmonyPriority(Priority.Low)]   // after the item sync's postfix registered the drop
        private static void DropPostfix(Inventory __instance, Item item)
        {
            try { RoachCounter.AfterDrop(__instance, item); }
            catch (Exception e) { CtLog.Warn("[Entities] drop layer: " + e.Message); }
        }

        [HarmonyPatch(typeof(DEN_Roach), nameof(DEN_Roach.Update))]
        [HarmonyPrefix]
        private static bool UpdatePrefix(DEN_Roach __instance) => RoachCounter.RunsAi(__instance);
    }
}
