using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    /// <summary>
    /// World items: identity, host-arbitrated pickups, drops, removal, runtime-spawn adoption.
    ///
    /// Pickup arbitration is OPTIMISTIC: the picker takes the item at once (no input latency) and asks the host. The
    /// host grants the first request it sees (or its own local pickup) and tells everyone to remove their world copy;
    /// a losing picker gets ItemPickupDenied and the item is taken back out of its inventory (destroyed when someone
    /// else owns it, put back into the world when the host merely refused). Contested pickups are rare and the undo
    /// only touches the loser's own inventory, so this beats paying a round trip on every pickup.
    /// </summary>
    public static class Items
    {
        /// <summary>Host: item ids that left the world (taken into someone's inventory or destroyed) → owner peer.</summary>
        private static readonly Dictionary<NetId, byte> _taken = new Dictionary<NetId, byte>();
        /// <summary>Client: optimistic pickups awaiting the host.</summary>
        private static readonly Dictionary<NetId, (Item item, NetItem obj, float time, WorldPlacement where)> _pending = new Dictionary<NetId, (Item, NetItem, float, WorldPlacement)>();

        /// <summary>
        /// Dev switch (<c>itemfix off</c>) for before/after comparisons of the 0.3.9 item fixes: inventory items detached
        /// from replication, refused pickups restored to the world, denizen items taken locally, thrown things bouncing
        /// off players. Always on in normal play.
        /// </summary>
        internal static bool FixesOn = true;

        /// <summary>Host dev hook (<c>refusenext N</c>): refuse the next N client pickups (as if out of range / reserved).</summary>
        internal static int DevRefuseNext;

        /// <summary>Ledger / resync entries that resolved to an item in the local inventory and were left alone.</summary>
        public static int ResyncKept;

        /// <summary>The world object of an item that is in the local player's inventory (hand, bag, pouch) right now.</summary>
        internal static bool IsInLocalInventory(GameObject go)
        {
            if (go == null) return false;
            var io = go.GetComponent<Item_Object>();
            if (io != null && io.itemData != null && io.itemData.inventory != null) return true;
            var inv = Inventory.instance;
            return inv != null && inv.itemRoot != null && go.transform.IsChildOf(inv.itemRoot);
        }

        /// <summary>Client: refused pickups whose world object was put back into the world (dev / log counter).</summary>
        public static int RestoredToWorld;

        /// <summary>
        /// Where a world item was before an optimistic pickup: parent, pose, scale and the layer of every object of its
        /// hierarchy. A refused pickup puts it back exactly like this. Vanilla can move the world object into the bag
        /// before the host answered (pocket key, drag into the bag): Inventory.AddItemToInventoryScreen re-parents
        /// Item.dropObject under Inventory.itemRoot, puts its renderers on the "Inventory" layer and scales it, so merely
        /// re-activating it left an item that the world camera no longer drew and the inventory view drew at the
        /// pickup spot.
        /// </summary>
        internal sealed class WorldPlacement
        {
            public Transform Parent;
            public Vector3 Position;
            public Quaternion Rotation;
            public Vector3 Scale;
            public readonly List<(GameObject go, int layer)> Layers = new List<(GameObject, int)>();

            public static WorldPlacement Capture(Transform t)
            {
                var w = new WorldPlacement { Parent = t.parent, Position = t.position, Rotation = t.rotation, Scale = t.localScale };
                foreach (var c in t.GetComponentsInChildren<Transform>(true)) w.Layers.Add((c.gameObject, c.gameObject.layer));
                return w;
            }

            public void Restore(Transform t)
            {
                t.SetParent(Parent, true);
                t.SetPositionAndRotation(Position, Rotation);
                t.localScale = Scale;
                foreach (var (go, layer) in Layers) if (go != null) go.layer = layer;
                var rb = t.GetComponent<Rigidbody>();
                if (rb != null) { rb.position = Position; rb.rotation = Rotation; if (!rb.isKinematic) rb.linearVelocity = Vector3.zero; }
            }
        }
        private static readonly List<(GameObject go, int frame, float time, bool suppressedBirth)> _adopt = new List<(GameObject, int, float, bool)>();
        /// <summary>CL_Props instantiated while a remote change / mirrored interaction was being applied (client duplicates).</summary>
        internal static readonly HashSet<int> SuppressedBirths = new HashSet<int>();

        public static int PendingCount => _pending.Count;
        public static int TakenCount => _taken.Count;
        public static int AdoptQueue => _adopt.Count;

        /// <summary>Raised for remote players' item use events (peer, hand, kind, prefab) — avatar animation hook.</summary>
        public static event Action<byte, int, ItemUseKind, string> RemoteItemUse;

        internal static readonly AccessTools.FieldRef<Item, Item_Object> DropObject = AccessTools.FieldRefAccess<Item, Item_Object>("dropObject");
        private static readonly System.Reflection.MethodInfo ClearItemFromInventory = AccessTools.Method(typeof(Inventory), "ClearItemFromInventory");

        public static void Init()
        {
            Net.On<ItemPickupRequest>(OnPickupRequest);
            Net.On<ItemTaken>(OnTaken);
            Net.On<ItemPickupDenied>(OnDenied);
            Net.On<ItemRemoved>(OnRemoved);
            Net.On<ItemUseEvent>((m, ctx) => { if (!ctx.IsLocal) try { RemoteItemUse?.Invoke(ctx.Sender, m.Hand, m.Kind, m.Prefab); } catch (Exception e) { CtLog.Error("RemoteItemUse", e); } });

            NetSpawner.RegisterKind(SpawnKinds.ItemObject, ItemFactory, ItemDespawn);
            // every despawn kind (items, entities = denizen items, props): never destroy what the local player carries
            NetSpawner.KeepOnDespawn = go => FixesOn && IsInLocalInventory(go);
            SpawnRouting.Register(10, go => go != null && go.GetComponent<Item_Object>() != null && AnnounceRuntime(go, NetConst.HostPeer));
        }

        public static void Reset()
        {
            _taken.Clear(); _pending.Clear(); _adopt.Clear(); SuppressedBirths.Clear();
        }

        public static void OnPeerLeft(byte peer) { }

        internal static bool IsTakenOnHost(NetId id) => _taken.ContainsKey(id);
        /// <summary>Host: who took a world item (picked up or removed it).</summary>
        internal static bool TryGetTaker(NetId id, out byte peer) => _taken.TryGetValue(id, out peer);

        /// <summary>Host: extra pickup rule (item id, requesting peer) → allowed. Set by PerPlayerItems (reserved copies).</summary>
        internal static Func<NetId, byte, bool> PickupFilter;

        /// <summary>
        /// &gt; 0 while the local inventory moves an item between its own hands (Inventory.SwapHands). Vanilla does that by
        /// DropItemFromHand → DropItemIntoWorld(item, Vector3.zero) followed by AddItemToHand in the same frame, so the
        /// world drop/pickup hooks must ignore it: the item never leaves the player (see ItemHandMoves.cs).
        /// </summary>
        internal static int LocalHandMoveDepth;

        // =============== attach / registration ===============

        /// <summary>Gets or adds the NetItem / NetBody for a world object (does not register).</summary>
        public static NetBody EnsureBody(GameObject go)
        {
            var nb = go.GetComponent<NetBody>();
            if (nb != null) return nb;
            nb = go.GetComponent<Item_Object>() != null ? go.AddComponent<NetItem>() : go.AddComponent<NetBody>();
            nb.Setup();
            return nb;
        }

        // =============== pickup ===============

        /// <summary>Inventory.AddItemToHand prefix logic. Returns false to block the pickup.</summary>
        internal static bool BeforeAddToHand(Inventory inv, Item item)
        {
            if (!Net.Active || item == null) return true;
            if (InteractScope.LocalEffectsBlocked) return false;    // re-running another player's interaction never fills OUR inventory
            if (LocalHandMoveDepth > 0) return true;                 // hand ↔ hand swap: not a world pickup
            if (item.inventory != null) return true;                 // bag / pocket / hand → hand: already ours, not a world pickup
            var drop = DropObject(item);
            if (drop == null || !drop.gameObject.activeInHierarchy) return true;   // not a world pickup
            var ni = drop.GetComponent<NetItem>();
            if (ni == null && Game.Entities.EntityPickups.OnLocalPickup(drop)) return true;   // a denizen picked up as an item (slug grub...)
            if (ni == null || !ni.IsRegistered) return true;        // unsynchronised object
            var id = ni.Id;
            if (Net.IsHost)
            {
                if (_taken.ContainsKey(id)) return false;           // a client already owns it
                _taken[id] = Net.LocalPeer;
                Ledger.Record(id, LedgerKind.ItemTaken);
                Net.Send(new ItemTaken { Id = id, Peer = Net.LocalPeer }, Target.Others);
                if (id.IsDynamic) NetSpawner.Despawn(id);
                Replicator.Unregister(ni);
                return true;
            }
            if (ni.LocallyTaken) return false;
            var where = WorldPlacement.Capture(drop.transform);
            ni.LocallyTaken = true; ni.TakenAt = Time.time;
            _pending[id] = (item, ni, Time.time, where);
            Net.Send(new ItemPickupRequest { Id = id }, Target.Host);
            return true;
        }

        private static void OnPickupRequest(ItemPickupRequest m, MessageContext ctx)
        {
            if (!Net.IsHost || ctx.IsLocal) return;
            var ni = Replicator.Get<NetItem>(m.Id);
            DenyReason? deny = null;
            if (_taken.ContainsKey(m.Id)) deny = DenyReason.Taken;
            else if (ni == null || ni.ItemObject == null) deny = DenyReason.Gone;
            else if (!ni.gameObject.activeInHierarchy) deny = DenyReason.Taken;
            else if (!ni.ItemObject.canPickup) deny = DenyReason.NotAllowed;
            else if (!InteractScope.InRange(ctx.Sender, ni.transform.position, 12f)) deny = DenyReason.NotAllowed;
            else if (PickupFilter != null && !PickupFilter(m.Id, ctx.Sender)) deny = DenyReason.NotAllowed;
            else if (DevRefuseNext > 0) { DevRefuseNext--; deny = DenyReason.NotAllowed; CtLog.Info($"[Items] dev: refusing #{ctx.Sender}'s pickup of {m.Id}"); }
            if (deny.HasValue)
            {
                Net.Send(new ItemPickupDenied { Id = m.Id, Reason = deny.Value }, Target.ToPeer(ctx.Sender));
                return;
            }
            _taken[m.Id] = ctx.Sender;
            Ledger.Record(m.Id, LedgerKind.ItemTaken);
            // host-side pickup reactions (pickupEvent, artifact device wiring); inventory effects stay with the picker
            try { ni.ItemObject.OnPickup(); } catch (Exception e) { CtLog.Warn("host OnPickup: " + e.Message); }
            Net.Send(new ItemTaken { Id = m.Id, Peer = ctx.Sender }, Target.Others);
            if (m.Id.IsDynamic) NetSpawner.Despawn(m.Id);
            RemoveWorldCopy(m.Id, ni);
        }

        private static void OnTaken(ItemTaken m, MessageContext ctx)
        {
            if (ctx.IsLocal || Net.IsHost) return;
            if (m.Peer == Net.LocalPeer)
            {
                if (_pending.TryGetValue(m.Id, out var p))
                {
                    _pending.Remove(m.Id);
                    if (p.obj != null) { p.obj.LocallyTaken = false; Replicator.Unregister(p.obj); }
                }
                return;
            }
            var ni = InteractScope.Resolve<NetItem>(m.Id);
            if (ni != null && ni.LocallyTaken) return;                // we lost the race: the denial undoes it
            RemoveWorldCopy(m.Id, ni);
        }

        private static void RemoveWorldCopy(NetId id, NetItem ni)
        {
            if (ni == null) { Ledger.ApplyLater(id, LedgerKind.ItemTaken); return; }
            var item = ni.ItemObject != null ? ni.ItemObject.itemData : null;
            if (item != null && item.inventory != null) { Replicator.Unregister(ni); return; }   // it is in OUR inventory
            Replicator.Unregister(ni);
            using (Net.Suppress())
            {
                if (id.IsDynamic) UnityEngine.Object.Destroy(ni.gameObject);
                else ni.gameObject.SetActive(false);
            }
        }

        private static void OnDenied(ItemPickupDenied m, MessageContext ctx)
        {
            if (!ctx.FromHost || !_pending.TryGetValue(m.Id, out var p)) return;
            _pending.Remove(m.Id);
            UndoPickup(p.item, p.obj, m.Reason != DenyReason.NotAllowed, p.where);
        }

        private static readonly System.Reflection.FieldInfo PouchesField = AccessTools.Field(typeof(Inventory), "pouches");
        private static readonly System.Reflection.MethodInfo CalcEncumbrance = AccessTools.Method(typeof(Inventory), "CalculateEncumberance");

        /// <summary>Takes an item out of the bag and its pouch without destroying its world object (vanilla pouch removal).</summary>
        private static void RemoveFromBagKeepObject(Inventory inv, Item item)
        {
            if (PouchesField?.GetValue(inv) is System.Collections.IEnumerable pouches)
                foreach (var o in pouches)
                {
                    if (!(o is Inventory.Pouch pouch) || pouch.pouchItems == null || !pouch.pouchItems.Contains(item)) continue;
                    pouch.RemoveItemFromPouch(item);
                }
            inv.bagItems.Remove(item);
            try { CalcEncumbrance?.Invoke(inv, CalcEncumbrance.GetParameters().Length == 0 ? null : new object[] { true }); } catch { }
        }

        private static void UndoPickup(Item item, NetItem ni, bool destroy, WorldPlacement where)
        {
            var inv = Inventory.instance;
            using (Net.Suppress())
            {
                try
                {
                    if (inv != null && item != null)
                    {
                        bool inHand = false;
                        foreach (var h in inv.itemHands) if (h != null && h.currentItem == item) inHand = true;
                        if (inHand) inv.ClearItemFromHand(item);
                        // Inventory.ClearItemFromInventory DELETES a bag item (Item.ClearDropObject destroys the world
                        // object): right when another player owns it, wrong for a refused pickup, whose world object
                        // must survive (0.3.8: a refused pickup that was already pocketed vanished on the picker's
                        // machine while the host still had it in the world)
                        else if (destroy || !FixesOn) ClearItemFromInventory?.Invoke(inv, new object[] { item });
                        else RemoveFromBagKeepObject(inv, item);
                        inv.bagItems.Remove(item);
                    }
                    if (destroy)
                    {
                        if (item != null) { item.inventory = null; item.Destroy(false); }
                        if (ni != null) UnityEngine.Object.Destroy(ni.gameObject);
                    }
                    else if (ni != null)
                    {
                        if (item != null) { item.inventory = null; item.inBag = false; }
                        bool movedAway = where != null && ni.transform.parent != where.Parent;
                        if (FixesOn) where?.Restore(ni.transform);
                        ni.LocallyTaken = false;
                        ni.gameObject.SetActive(true);
                        RestoredToWorld++;
                        CtLog.Info($"[Items] refused pickup of {ni.name} {ni.Id}: put back into the world{(movedAway && FixesOn ? " (it was already in the bag: re-parented, layers and scale restored)" : "")}");
                    }
                    else CtLog.Info("[Items] refused pickup: the world object is gone here");
                }
                catch (Exception e) { CtLog.Warn("Undo pickup failed: " + e.Message); }
            }
            CtLog.Debug($"[Items] pickup undone ({(destroy ? "taken by another player" : "refused")})");
        }

        // =============== drop ===============

        /// <summary>Inventory.DropItemIntoWorld postfix: the local player put an item into the world.</summary>
        internal static void AfterDropIntoWorld(Inventory inv, Item item)
        {
            if (!Net.Active || Net.Suppressed || item == null || inv != Inventory.instance) return;
            if (LocalHandMoveDepth > 0) return;   // SwapHands' transient drop at Vector3.zero: the item goes straight back into a hand
            var drop = DropObject(item);
            if (drop == null) return;
            var nb = EnsureBody(drop.gameObject) as NetItem;
            if (nb == null) return;
            if (nb.IsRegistered) Replicator.Unregister(nb);
            nb.LocalOrigin = true;
            nb.LocallyTaken = false;
            nb.HeldLocally = false;
            nb.MarkOwnedNow();
            var vel = nb.Rigid != null ? nb.Rigid.linearVelocity : Vector3.zero;
            string json = SafeJson(item);
            NetSpawner.Announce(SpawnKinds.ItemObject, drop.gameObject, nb, w => WriteItemExtra(w, item.prefabName, json, drop.transform, vel), Net.LocalPeer);
        }

        private static string SafeJson(Item item)
        {
            try { return item.GetSaveInfo().data; } catch (Exception e) { CtLog.Warn("Item json: " + e.Message); return ""; }
        }

        private static void WriteItemExtra(BitWriter w, string prefab, string json, Transform t, Vector3 vel)
        {
            w.WriteString(prefab ?? "", 128);
            w.WriteJson(json);
            ushort lvl = InteractScope.LevelFor(t);
            if (lvl != LevelSpace.NoLevel && LevelSpace.TryGetLevel(lvl, out var lt)) vel = lt.InverseTransformVector(vel);
            w.WriteHalfVector3(vel);
        }

        /// <summary>Host (or a client for its own local spawns): announce a runtime item/prop that the game created.</summary>
        internal static bool AnnounceRuntime(GameObject go, byte authority)
        {
            if (!Net.Active || go == null) return false;
            // props that are AI entities (DEN_Turret) are replicated by the Entities module
            if (go.GetComponent<Item_Object>() == null && go.GetComponent<AIGameEntity>() != null) return false;
            if (ArtifactAltar.IsLocalOnly(go)) return true;   // this player's own altar artifacts stay local
            var nb = EnsureBody(go);
            if (nb.IsRegistered) return true;
            var vel = nb.Rigid != null ? nb.Rigid.linearVelocity : Vector3.zero;
            if (nb is NetItem ni && ni.ItemObject != null && ni.ItemObject.itemData != null)
            {
                var item = ni.ItemObject.itemData;
                string json = SafeJson(item);
                ni.LocalOrigin = authority == Net.LocalPeer;
                NetSpawner.Announce(SpawnKinds.ItemObject, go, nb, w => WriteItemExtra(w, item.prefabName, json, go.transform, vel), authority);
                return true;
            }
            return Props.AnnounceProp(go, nb, authority, vel);
        }

        private static GameObject ItemFactory(in SpawnInfo info, BitReader extra)
        {
            string prefab = extra.ReadString(128);
            string json = extra.ReadJson();
            Vector3 vel = extra.ReadHalfVector3();
            if (extra.Overflow || string.IsNullOrEmpty(prefab)) return null;
            if (!LevelSpace.TryToWorld(info.Level, info.LocalPosition, out var pos)) return null;
            var asset = CL_AssetManager.GetItemObjectPrefab(prefab);
            if (asset == null) { CtLog.Warn("[Items] unknown item prefab " + prefab); return null; }
            var rot = LevelSpace.RotToWorld(info.Level, info.Rotation);
            Item_Object io;
            using (Net.Suppress())
            {
                io = UnityEngine.Object.Instantiate(asset, pos, rot, InteractScope.LevelParent(info.Level));
                io.transform.localScale = asset.transform.localScale;
                ApplyItemJson(io, prefab, json);
            }
            var ni = io.gameObject.AddComponent<NetItem>();
            ni.Setup();
            if (ni.Rigid != null)
            {
                if (info.Authority == Net.LocalPeer)
                {
                    if (info.Level != LevelSpace.NoLevel && LevelSpace.TryGetLevel(info.Level, out var lt)) vel = lt.TransformVector(vel);
                    ni.Rigid.isKinematic = false; ni.Rigid.linearVelocity = vel;
                }
            }
            return io.gameObject;
        }

        private static void ApplyItemJson(Item_Object io, string prefab, string json)
        {
            if (string.IsNullOrEmpty(json) || io.itemData == null) return;
            try
            {
                io.SetSaveInfo(new SaveableInfo { id = prefab, data = json }, null);
                var parsed = JsonUtility.FromJson<Item>(json);
                if (parsed != null)
                {
                    if (parsed.itemTags != null) io.itemData.itemTags = new List<string>(parsed.itemTags);
                    io.itemData.worth = parsed.worth;
                    io.itemData.used = parsed.used;
                }
            }
            catch (Exception e) { CtLog.Warn("[Items] item data for " + prefab + ": " + e.Message); }
        }

        private static void ItemDespawn(GameObject go)
        {
            if (go == null) return;
            var ni = go.GetComponent<NetItem>();
            if (ni != null && ni.ItemObject != null && ni.ItemObject.itemData != null && ni.ItemObject.itemData.inventory != null)
            {
                Replicator.Unregister(ni);   // it is in our inventory: keep the object
                return;
            }
            UnityEngine.Object.Destroy(go);
        }

        // =============== removal (recycler, machines, consumed in world) ===============

        /// <summary>Item.Destroy: returns the registered world NetItem about to be destroyed (prefix), or null.</summary>
        internal static NetItem WorldItemOf(Item item)
        {
            if (!Net.Active || item == null || item.inventory != null) return null;
            var drop = DropObject(item);
            if (drop == null) return null;
            var ni = drop.GetComponent<NetItem>();
            return ni != null && ni.IsRegistered && !ni.LocallyTaken ? ni : null;
        }

        internal static void AfterWorldItemDestroyed(NetId id)
        {
            if (Net.Suppressed || id.IsNone) return;
            if (Replicator.TryGet(id, out var dying)) Replicator.Unregister(dying);   // its OnDestroy must not despawn again
            if (Net.IsHost)
            {
                _taken[id] = Net.LocalPeer;
                Ledger.Record(id, LedgerKind.ItemTaken);
                Net.Send(new ItemRemoved { Id = id }, Target.Others);
                if (id.IsDynamic) NetSpawner.Despawn(id);
            }
            else Net.Send(new ItemRemoved { Id = id }, Target.Host);
        }

        /// <summary>
        /// Item.Destroy prefix for a world item that has no NetItem: a level-placed denizen item (roach, grub) consumed
        /// in the world (Amalgamator input). It is entity-replicated only, so it is reported as taken.
        /// </summary>
        internal static void BeforeWorldDenizenDestroyed(Item item)
        {
            if (Net.Suppressed || item == null || item.inventory != null) return;
            var drop = DropObject(item);
            if (drop == null || !drop.gameObject.activeInHierarchy || drop.GetComponent<NetItem>() != null) return;
            Game.Entities.EntityPickups.OnLocalConsumed(drop.GetComponent<GameEntity>());
        }

        private static void OnRemoved(ItemRemoved m, MessageContext ctx)
        {
            if (ctx.IsLocal) return;
            var ni = InteractScope.Resolve<NetItem>(m.Id);
            if (Net.IsHost)
            {
                if (_taken.ContainsKey(m.Id)) return;
                if (ni == null || !InteractScope.InRange(ctx.Sender, ni.transform.position, 30f)) return;
                _taken[m.Id] = ctx.Sender;
                Ledger.Record(m.Id, LedgerKind.ItemTaken);
                Net.Send(new ItemRemoved { Id = m.Id }, Target.Others);
                if (m.Id.IsDynamic) NetSpawner.Despawn(m.Id);
            }
            else if (!ctx.FromHost) return;
            if (ni == null) { Ledger.ApplyLater(m.Id, LedgerKind.ItemTaken); return; }
            RemoveWorldCopy(m.Id, ni);
        }

        // =============== runtime spawn adoption ===============

        internal static void QueueAdopt(GameObject go)
        {
            if (!Net.Active || go == null) return;
            bool supp = SuppressedBirths.Remove(go.GetInstanceID());
            _adopt.Add((go, Time.frameCount, Time.time, supp));
        }

        internal static void TickAdoption()
        {
            for (int i = _adopt.Count - 1; i >= 0; i--)
            {
                var (go, frame, time, supp) = _adopt[i];
                if (go == null) { _adopt.RemoveAt(i); continue; }
                // AI entities that are also props (DEN_Turret) are replicated by the Entities module, never adopted
                // here (a client would otherwise destroy the host-spawned copy as a "suppressed birth")
                if (go.GetComponent<Item_Object>() == null && go.GetComponent<AIGameEntity>() != null) { _adopt.RemoveAt(i); continue; }
                if (Time.frameCount <= frame) continue;
                if (ArtifactAltar.IsLocalOnly(go)) { _adopt.RemoveAt(i); continue; }   // this player's own altar artifacts
                if (go.GetComponent<NetAnchor>() != null) { _adopt.RemoveAt(i); continue; }   // piton / artifact handhold: own spawn kind
                var nb = go.GetComponent<NetBody>();
                if (nb != null && (nb.IsRegistered || (nb is NetItem ni && (ni.LocalOrigin || ni.LocallyTaken)))) { _adopt.RemoveAt(i); continue; }
                // a denizen item already replicated as an entity (level-placed, or spawned through the entity route)
                var en = Game.Entities.EntityNet.Of(go.GetComponent<GameEntity>());
                if (en != null && en.IsRegistered) { _adopt.RemoveAt(i); continue; }
                var io = go.GetComponent<Item_Object>();
                if (io != null && io.itemData != null && io.itemData.inventory != null) { _adopt.RemoveAt(i); continue; }
                ushort level = LevelSpace.LevelOf(go.transform);
                if (level == LevelSpace.NoLevel) { _adopt.RemoveAt(i); continue; }   // outside streamed levels: not synchronised
                if (!StaticIds.IsIndexed(level))
                {
                    if (Time.time - time > 15f) _adopt.RemoveAt(i);
                    continue;
                }
                _adopt.RemoveAt(i);
                if (StaticIds.TryGet(go.transform, out var sid) && sid.IsStatic)
                {
                    StaticObjects.RegisterStatic(go, sid);     // part of the level, missed at index time
                    continue;
                }
                if (Net.IsHost) AnnounceRuntime(go, NetConst.HostPeer);
                else if (supp) UnityEngine.Object.Destroy(go);     // client duplicate of a host-side effect
                else AnnounceRuntime(go, Net.LocalPeer);          // client's own local spawn (crafting, perk spawner)
            }
        }

        internal static void TickPending()
        {
            if (_pending.Count == 0) return;
            List<NetId> stale = null;
            foreach (var kv in _pending)
                if (Time.time - kv.Value.time > 6f) (stale ?? (stale = new List<NetId>())).Add(kv.Key);
            if (stale == null) return;
            foreach (var id in stale)
            {
                var p = _pending[id];
                _pending.Remove(id);
                if (p.obj != null) { p.obj.LocallyTaken = false; Replicator.Unregister(p.obj); }   // no answer: keep it
            }
        }


        internal static void SendUse(Item item, ItemUseKind kind)
        {
            if (!Net.Active || Net.Suppressed || item == null) return;
            var inv = Inventory.instance;
            if (inv == null || item.inventory != inv) return;
            int hand = 0;
            for (int i = 0; i < inv.itemHands.Length; i++) if (inv.itemHands[i]?.currentItem == item) hand = i;
            Net.Send(new ItemUseEvent { Hand = (byte)hand, Kind = kind, Prefab = item.prefabName }, Target.Others, Delivery.Unreliable);
        }

        public static string Describe()
        {
            int reg = 0;
            foreach (var o in Replicator.Objects.Values) if (o is NetItem) reg++;
            return $"items reg={reg} pending={_pending.Count} taken={_taken.Count} adoptQ={_adopt.Count} restored={RestoredToWorld} staleUnreg={NetItem.StaleUnregistered}";
        }
    }
}
