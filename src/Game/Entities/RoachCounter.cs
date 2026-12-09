using System;
using System.Collections.Generic;
using ClimbTogether.Game.Interact;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    public static class RoachCounter
    {
        public static int LayersSent, LayersApplied, LayersPending, AiSkippedFrames;

        private static readonly Dictionary<NetId, (byte layer, float until, byte sender)> _pending = new Dictionary<NetId, (byte, float, byte)>();
        private static readonly List<NetItem> _kept = new List<NetItem>();

        public static void Init() => Net.On<ItemDropLayerMsg>(OnLayer);

        internal static void Clear() { _pending.Clear(); _kept.Clear(); }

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
            if (m.Layer > 31) return;
            if (Replicator.TryGet(m.Id, out var o) && o != null) { if (Allowed(o, ctx.Sender)) Apply(o.gameObject, m.Layer, m.Id); }
            else { _pending[m.Id] = (m.Layer, Time.time + 10f, ctx.Sender); LayersPending++; }
        }

        internal static void Tick()
        {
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
                if (Replicator.TryGet(kv.Key, out var o) && o != null) { if (Allowed(o, kv.Value.sender)) Apply(o.gameObject, kv.Value.layer, kv.Key); (done ?? (done = new List<NetId>())).Add(kv.Key); }
                else if (Time.time > kv.Value.until) (done ?? (done = new List<NetId>())).Add(kv.Key);
            }
            if (done != null) foreach (var id in done) _pending.Remove(id);
        }

        private static bool Allowed(NetObject o, byte sender)
        {
            if (!(o is NetItem)) return false;
            if (sender == NetConst.HostPeer) return true;
            var p = PlayerRegistry.Get(sender);
            return AIPlayer.Placed(p) && Vector3.Distance(p.Position, o.transform.position) <= 20f;
        }

        private static void Apply(GameObject go, byte layer, NetId id)
        {
            if (go == null || layer > 31) return;
            int scanner = LayerMask.NameToLayer("Scanner");
            go.layer = layer;
            foreach (var r in go.GetComponentsInChildren<Renderer>(true))
                if (r.gameObject.layer != scanner) r.gameObject.layer = layer;
            LayersApplied++;
            CtLog.Info($"[Entities] {go.name} {id}: drop layer {LayerMask.LayerToName(layer)} applied");
        }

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
        [HarmonyPriority(Priority.Low)]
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
