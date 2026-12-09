using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    public static class Bazaar
    {
        private static readonly LevelKeyed<StockEntry> _hostStock = new LevelKeyed<StockEntry>();
        private static readonly PendingStates<StockEntry> _pending = new PendingStates<StockEntry>("Bazaar", (id, e, slot) => Apply(slot, e));
        public static int Spawned, Received, Fixed, Built;

        public static void Init()
        {
            Net.On<BazaarStock>(OnStock);
        }

        public static void Reset() { _hostStock.Clear(); _pending.Clear(); }

        public static void OnLevelIndexed(ushort level, Transform root) => ApplyPending();

        public static void OnLevelForgotten(ushort level)
        {
            _hostStock.ForgetLevel(level);
            _pending.ForgetLevel(level);
        }


        internal static void AfterSpawn(ENV_RoachTrader.RoachTradeGroup g)
        {
            if (!Net.IsHost || g == null || g.spawnLocations == null) return;
            var list = new List<StockEntry>();
            foreach (var loc in g.spawnLocations)
            {
                if (loc == null || !StaticIds.TryGet(loc, out var slot) || !slot.IsStatic) continue;
                Item_Object io = null;
                for (int c = loc.childCount - 1; c >= 0 && io == null; c--) io = loc.GetChild(c).GetComponent<Item_Object>();
                if (io == null || io.itemData == null) continue;
                if (!Items.AnnounceRuntime(io.gameObject, NetConst.HostPeer)) continue;
                var ni = io.GetComponent<NetItem>();
                if (ni == null || !ni.IsRegistered) continue;
                var e = new StockEntry { Slot = slot, Item = ni.Id, Prefab = io.itemData.prefabName, Json = Json(io.itemData) };
                _hostStock[slot] = e;
                list.Add(e);
                Spawned++;
            }
            if (list.Count == 0) return;
            CtLog.Info($"[Bazaar] {list.Count} items for sale at {(g.spawnLocations.Count > 0 && g.spawnLocations[0] != null ? g.spawnLocations[0].root.name : "?")}");
            Net.Send(new BazaarStock { Entries = list.ToArray() }, Target.Others);
        }

        private static string Json(Item item)
        {
            try { return item.GetSaveInfo().data ?? ""; }
            catch (Exception e) { CtLog.Warn("[Bazaar] item json: " + e.Message); return ""; }
        }

        private static List<StockEntry> LiveEntries(ushort? levelKey)
        {
            var list = new List<StockEntry>();
            List<NetId> gone = null;
            foreach (var kv in _hostStock.Map)
            {
                if (levelKey.HasValue && kv.Key.LevelInstance != levelKey.Value) continue;
                var ni = Replicator.TryGet(kv.Value.Item, out var o) ? o as NetItem : null;
                bool forSale = ni != null && ni.ItemObject != null && ni.ItemObject.itemData != null
                               && ni.ItemObject.itemData.HasTag("unpurchased") && !Items.IsTakenOnHost(kv.Value.Item);
                if (!forSale) { (gone ?? (gone = new List<NetId>())).Add(kv.Key); continue; }
                list.Add(kv.Value);
            }
            if (gone != null) foreach (var id in gone) _hostStock.Remove(id);
            return list;
        }

        internal static void SendLevel(byte peer, ushort level)
        {
            if (_hostStock.Count == 0) return;
            var list = LiveEntries(NetId.LevelInstanceKey(level));
            for (int i = 0; i < list.Count; i += BazaarStock.MaxEntries)
                Net.Send(new BazaarStock { Entries = list.GetRange(i, Math.Min(BazaarStock.MaxEntries, list.Count - i)).ToArray() }, Target.ToPeer(peer));
        }

        internal static void WriteAll(BitWriter w)
        {
            var list = LiveEntries(null);
            int chunks = (list.Count + BazaarStock.MaxEntries - 1) / BazaarStock.MaxEntries;
            w.WriteVarUInt((uint)chunks);
            for (int i = 0; i < chunks; i++)
            {
                int start = i * BazaarStock.MaxEntries;
                new BazaarStock { Entries = list.GetRange(start, Math.Min(BazaarStock.MaxEntries, list.Count - start)).ToArray() }.Write(w);
            }
        }


        private static void OnStock(BazaarStock m, MessageContext ctx)
        {
            if (Net.IsHost || !ctx.FromHost || m.Entries == null) return;
            foreach (var e in m.Entries) { _pending.Add(e.Slot, e); Received++; }
            ApplyPending();
        }

        internal static void ReadAll(BitReader r)
        {
            uint chunks = r.ReadVarUInt();
            if (chunks > 256) { r.MarkOverflow(); return; }
            for (uint i = 0; i < chunks && !r.Overflow; i++)
            {
                var m = default(BazaarStock);
                m.Read(r);
                if (r.Overflow || m.Entries == null) return;
                foreach (var e in m.Entries) _pending.Add(e.Slot, e);
            }
            ApplyPending();
        }

        private static void ApplyPending()
        {
            if (!Net.IsHost) _pending.ApplyResolvable();
        }

        private static void Apply(Transform slot, StockEntry e)
        {
            if (e.Item.IsNone || !e.Item.IsDynamic) return;
            if (Replicator.TryGet(e.Item, out var existing) && existing != null)
            {
                FixUp(existing.gameObject);
                Fixed++;
                return;
            }
            var asset = FindAsset(e.Prefab);
            if (asset == null) { CtLog.Warn("[Bazaar] unknown item prefab " + e.Prefab); return; }
            Item_Object io;
            using (Net.Suppress())
            {
                io = UnityEngine.Object.Instantiate(asset, slot);
                io.transform.localPosition = Vector3.zero;
                io.transform.localRotation = Quaternion.identity;
                Items.ApplyItemJson(io, e.Prefab, e.Json);
            }
            var ni = io.gameObject.AddComponent<NetItem>();
            ni.Setup();
            Replicator.Register(ni, e.Item, NetConst.HostPeer);
            FixUp(io.gameObject);
            Built++;
            CtLog.Info($"[Bazaar] built missing sale item {e.Prefab} ({e.Item}) at {slot.name}");
        }

        private static Item_Object FindAsset(string prefab)
        {
            if (string.IsNullOrEmpty(prefab)) return null;
            Item_Object io = null;
            try { io = CL_AssetManager.GetItemObjectPrefab(prefab); } catch { }
            if (io != null) return io;
            try { var go = CL_AssetManager.GetAssetGameObject(prefab); return go != null ? go.GetComponent<Item_Object>() : null; }
            catch { return null; }
        }

        private static void FixUp(GameObject go)
        {
            var io = go != null ? go.GetComponent<Item_Object>() : null;
            if (io == null || io.itemData == null || !io.itemData.HasTag("unpurchased")) return;
            var tagger = io.GetTagger();
            if (tagger != null)
            {
                if (!tagger.HasTag("ItemLocked")) tagger.AddTag("ItemLocked");
                if (!tagger.HasTag("Vended")) tagger.AddTag("Vended");
            }
            var rb = go.GetComponent<Rigidbody>();
            if (rb != null) rb.isKinematic = true;
        }

        public static string Describe() => $"bazaar hostStock={_hostStock.Count} spawned={Spawned} recv={Received} fixed={Fixed} built={Built} pending={_pending.Count}";
    }
}
