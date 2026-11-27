using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    /// <summary>
    /// Bazaar (roach trader) stock.
    /// <para>Vanilla: ENV_RoachTrader.Start runs RoachTradeGroup.Spawn for each trade group: it picks trades with the
    /// level-seeded RNG (and the LOCAL player's perks), clones each item, parents its drop object to a spawn location,
    /// makes it kinematic, tags it "ItemLocked"/"Vended" (ObjectTagger) and "unpurchased" (item tags; worth = price).
    /// ENV_Barterer (the counter) values everything in its zone and TryPurchase removes "unpurchased" from the items
    /// placed on it.</para>
    /// <para>In a session the host alone rolls the stock (clients skip Spawn). Before, the spawned items were left to
    /// generic runtime-spawn adoption and did not reliably show up on clients. Now the host registers each sale item
    /// right away (dynamic id, normal item replication: pose, "unpurchased", canPickup) and sends an explicit
    /// <see cref="BazaarStock"/> list (slot static id → item id, prefab, item json) live, on level requests and in
    /// the join sync. A client fixes up the replicated copy (ObjectTagger tags), or, if that copy never arrived,
    /// builds the item itself at the slot and registers it under the host's id (a late spawn message is then ignored
    /// as a duplicate). Purchases stay host-validated: the counter's button press is replicated, TryPurchase runs on
    /// the host only, the sold state comes back through the item replication and Machines replays the trader's
    /// accept/deny effects.</para>
    /// </summary>
    public static class Bazaar
    {
        private static readonly Dictionary<NetId, StockEntry> _hostStock = new Dictionary<NetId, StockEntry>();
        private static readonly Dictionary<NetId, StockEntry> _pending = new Dictionary<NetId, StockEntry>();
        public static int Spawned, Received, Fixed, Built;

        public static void Init()
        {
            Net.On<BazaarStock>(OnStock);
            Net.On<DeviceStateRequest>(OnLevelRequest);
            JoinSync.Register("bazaar", 31, w => new BazaarStock { Entries = LiveEntries(null).ToArray() }.Write(w), ReadJoin);
        }

        public static void Reset() { _hostStock.Clear(); _pending.Clear(); }

        public static void OnLevelIndexed(ushort level, Transform root) => ApplyPending();

        public static void OnLevelForgotten(ushort level)
        {
            ushort key = NetId.LevelInstanceKey(level);
            Prune(_hostStock, key);
            Prune(_pending, key);
        }

        private static void Prune(Dictionary<NetId, StockEntry> d, ushort key)
        {
            List<NetId> rm = null;
            foreach (var id in d.Keys) if (id.LevelInstance == key) (rm ?? (rm = new List<NetId>())).Add(id);
            if (rm != null) foreach (var id in rm) d.Remove(id);
        }

        // ---------------- host ----------------

        /// <summary>RoachTradeGroup.Spawn postfix (host): register and publish what was put up for sale.</summary>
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

        /// <summary>Host: stock still for sale (optionally of one level instance key).</summary>
        private static List<StockEntry> LiveEntries(ushort? levelKey)
        {
            var list = new List<StockEntry>();
            List<NetId> gone = null;
            foreach (var kv in _hostStock)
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

        private static void OnLevelRequest(DeviceStateRequest m, MessageContext ctx)
        {
            if (!Net.IsHost || ctx.IsLocal || _hostStock.Count == 0) return;
            var list = LiveEntries(NetId.LevelInstanceKey(m.Level));
            if (list.Count > 0) Net.Send(new BazaarStock { Entries = list.ToArray() }, Target.ToPeer(ctx.Sender));
        }

        // ---------------- client ----------------

        private static void OnStock(BazaarStock m, MessageContext ctx)
        {
            if (Net.IsHost || !ctx.FromHost || m.Entries == null) return;
            foreach (var e in m.Entries) { _pending[e.Slot] = e; Received++; }
            ApplyPending();
        }

        private static void ReadJoin(BitReader r)
        {
            var m = default(BazaarStock);
            m.Read(r);
            if (r.Overflow || m.Entries == null) return;
            foreach (var e in m.Entries) _pending[e.Slot] = e;
            ApplyPending();
        }

        private static void ApplyPending()
        {
            if (Net.IsHost || _pending.Count == 0) return;
            List<NetId> done = null;
            foreach (var kv in _pending)
            {
                if (!StaticIds.TryResolve(kv.Key, out var slot) || slot == null) continue;
                try { Apply(slot, kv.Value); }
                catch (Exception e) { CtLog.Warn($"[Bazaar] stock {kv.Value.Prefab} at {kv.Key}: {e.Message}"); }
                (done ?? (done = new List<NetId>())).Add(kv.Key);
            }
            if (done != null) foreach (var id in done) _pending.Remove(id);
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
                ApplyJson(io, e.Prefab, e.Json);
            }
            var ni = io.gameObject.AddComponent<NetItem>();
            ni.Setup();
            Replicator.Register(ni, e.Item, NetConst.HostPeer);
            FixUp(io.gameObject);
            Built++;
            CtLog.Info($"[Bazaar] built missing sale item {e.Prefab} ({e.Item}) at {slot.name}");
        }

        /// <summary>Same lookups as vanilla Item.CreateDropObject (item database, then the generic asset database).</summary>
        private static Item_Object FindAsset(string prefab)
        {
            if (string.IsNullOrEmpty(prefab)) return null;
            Item_Object io = null;
            try { io = CL_AssetManager.GetItemObjectPrefab(prefab); } catch { }
            if (io != null) return io;
            try { var go = CL_AssetManager.GetAssetGameObject(prefab); return go != null ? go.GetComponent<Item_Object>() : null; }
            catch { return null; }
        }

        /// <summary>What vanilla Spawn sets beyond the item data: kinematic, ObjectTagger "ItemLocked"/"Vended".</summary>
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

        private static void ApplyJson(Item_Object io, string prefab, string json)
        {
            if (string.IsNullOrEmpty(json) || io.itemData == null) return;
            try
            {
                io.SetSaveInfo(new SaveableInfo { id = prefab, data = json }, null);
                var parsed = JsonUtility.FromJson<Item>(json);
                if (parsed == null) return;
                if (parsed.itemTags != null) io.itemData.itemTags = new List<string>(parsed.itemTags);
                io.itemData.worth = parsed.worth;
            }
            catch (Exception e) { CtLog.Warn("[Bazaar] item data for " + prefab + ": " + e.Message); }
        }

        public static string Describe() => $"bazaar hostStock={_hostStock.Count} spawned={Spawned} recv={Received} fixed={Fixed} built={Built} pending={_pending.Count}";
    }
}
