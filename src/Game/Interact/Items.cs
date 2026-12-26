using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    public static class Items
    {
        private static readonly Dictionary<NetId, byte> _taken = new Dictionary<NetId, byte>();
        private static readonly Dictionary<NetId, ulong> _takenOwner = new Dictionary<NetId, ulong>();
        private sealed class PendingPickup { public Item Item; public NetItem Obj; public float Time; public WorldPlacement Where; public bool Rechecked, Dropped; }
        private static readonly Dictionary<NetId, PendingPickup> _pending = new Dictionary<NetId, PendingPickup>();

        internal static bool FixesOn = true;

        internal static int DevRefuseNext;

        public static int ResyncKept;

        internal static bool IsInLocalInventory(GameObject go)
        {
            if (go == null) return false;
            var io = go.GetComponent<Item_Object>();
            if (io != null && io.itemData != null && io.itemData.inventory != null) return true;
            var inv = Inventory.instance;
            return inv != null && inv.itemRoot != null && go.transform.IsChildOf(inv.itemRoot);
        }

        internal static bool IsReusedLocally(GameObject go)
        {
            var ni = go != null ? go.GetComponent<NetItem>() : null;
            if (ni != null && (ni.LocallyTaken || (ni.IsRegistered && ni.Id.IsDynamic))) return true;
            return EquipmentLockers.InLocker(go);
        }

        public static int RestoredToWorld;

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
        internal static readonly HashSet<int> SuppressedBirths = new HashSet<int>();

        public static int PendingCount => _pending.Count;

        public static event Action<byte, int, ItemUseKind, string> RemoteItemUse;

        internal static readonly AccessTools.FieldRef<Item, Item_Object> DropObject = AccessTools.FieldRefAccess<Item, Item_Object>("dropObject");

        public static void Init()
        {
            Net.On<ItemPickupRequest>(OnPickupRequest);
            Net.On<ItemTaken>(OnTaken);
            Net.On<ItemPickupDenied>(OnDenied);
            Net.On<ItemRemoved>(OnRemoved);
            Net.On<ItemUseEvent>((m, ctx) => { if (!ctx.IsLocal) try { RemoteItemUse?.Invoke(ctx.Sender, m.Hand, m.Kind, m.Prefab); } catch (Exception e) { CtLog.Error("RemoteItemUse", e); } });

            NetSpawner.RegisterKind(SpawnKinds.ItemObject, ItemFactory, ItemDespawn);
            NetSpawner.KeepOnDespawn = go => FixesOn && IsInLocalInventory(go);
            SpawnRouting.Register(10, go => go != null && go.GetComponent<Item_Object>() != null && AnnounceRuntime(go, NetConst.HostPeer));
        }

        public static void Reset()
        {
            _taken.Clear(); _takenOwner.Clear(); _pending.Clear(); _adopt.Clear(); SuppressedBirths.Clear();
            GrenadeThrowers.Clear();
        }

        internal static bool IsTakenOnHost(NetId id) => _taken.ContainsKey(id);
        internal static bool TryGetTaker(NetId id, out byte peer) => _taken.TryGetValue(id, out peer);
        internal static bool TryGetTakerKey(NetId id, out ulong owner) => _takenOwner.TryGetValue(id, out owner);

        internal static ulong OwnerKey(byte peer)
        {
            var p = Net.GetPeer(peer);
            return p != null && p.SteamId != 0 ? p.SteamId : 0xFF00000000000000UL | peer;
        }

        private static void MarkTaken(NetId id, byte peer)
        {
            _taken[id] = peer;
            _takenOwner[id] = OwnerKey(peer);
        }

        internal static Func<NetId, byte, bool> PickupFilter;

        internal static int LocalHandMoveDepth;


        public static NetBody EnsureBody(GameObject go)
        {
            var nb = go.GetComponent<NetBody>();
            if (nb != null) return nb;
            nb = go.GetComponent<Item_Object>() != null ? go.AddComponent<NetItem>() : go.AddComponent<NetBody>();
            nb.Setup();
            return nb;
        }


        internal static bool BeforeAddToHand(Inventory inv, Item item)
        {
            if (!Net.Active || item == null) return true;
            if (InteractScope.LocalEffectsBlocked) return false;
            if (LocalHandMoveDepth > 0) return true;
            if (item.inventory != null) return true;
            var drop = DropObject(item);
            if (drop == null || !drop.gameObject.activeInHierarchy) return true;
            var ni = drop.GetComponent<NetItem>();
            if (ni == null && Game.Entities.EntityPickups.OnLocalPickup(drop)) return true;
            if (ni == null || !ni.IsRegistered) return true;
            var id = ni.Id;
            if (Net.IsHost)
            {
                if (_taken.ContainsKey(id)) return false;
                MarkTaken(id, Net.LocalPeer);
                Ledger.Record(id, LedgerKind.ItemTaken);
                Net.Send(new ItemTaken { Id = id, Peer = Net.LocalPeer }, Target.Others);
                if (id.IsDynamic) NetSpawner.Despawn(id);
                Replicator.Unregister(ni);
                return true;
            }
            if (ni.LocallyTaken)
            {
                if (!_pending.TryGetValue(id, out var again) || !again.Dropped) return false;
                again.Dropped = false;
                again.Item = item;
                return true;
            }
            var where = WorldPlacement.Capture(drop.transform);
            ni.LocallyTaken = true; ni.TakenAt = Time.time;
            _pending[id] = new PendingPickup { Item = item, Obj = ni, Time = Time.time, Where = where };
            Net.Send(new ItemPickupRequest { Id = id }, Target.Host);
            return true;
        }

        private static void OnPickupRequest(ItemPickupRequest m, MessageContext ctx)
        {
            if (!Net.IsHost || ctx.IsLocal) return;
            bool takenBySender = _taken.TryGetValue(m.Id, out var taker) && taker == ctx.Sender;
            if (takenBySender) { Net.Send(new ItemTaken { Id = m.Id, Peer = ctx.Sender }, Target.ToPeer(ctx.Sender)); return; }
            if (m.Recheck)
            {
                Net.Send(new ItemPickupDenied { Id = m.Id, Reason = _taken.ContainsKey(m.Id) ? DenyReason.Taken : DenyReason.NotAllowed }, Target.ToPeer(ctx.Sender));
                return;
            }
            var ni = Replicator.Get<NetItem>(m.Id);
            DenyReason? deny = null;
            if (_taken.ContainsKey(m.Id)) deny = DenyReason.Taken;
            else if (ni == null || ni.ItemObject == null) deny = DenyReason.Gone;
            else if (!ni.gameObject.activeSelf && ni.Authority != ctx.Sender) deny = DenyReason.Taken;
            else if (!ni.ItemObject.canPickup) deny = DenyReason.NotAllowed;
            else if (!InteractScope.InRange(ctx.Sender, ni.transform.position, 12f)) deny = DenyReason.NotAllowed;
            else if (PickupFilter != null && !PickupFilter(m.Id, ctx.Sender)) deny = DenyReason.NotAllowed;
            else if (DevRefuseNext > 0) { DevRefuseNext--; deny = DenyReason.NotAllowed; CtLog.Info($"[Items] dev: refusing #{ctx.Sender}'s pickup of {m.Id}"); }
            if (deny.HasValue)
            {
                CtLog.Info($"[Items] refused #{ctx.Sender}'s pickup of {(ni != null ? ni.name : "missing item")} {m.Id}: {deny.Value}" +
                    $" (taken by {(_taken.TryGetValue(m.Id, out var holder) ? "#" + holder : "nobody")}{(ni != null ? $", active={ni.gameObject.activeSelf}, authority #{ni.Authority}" : "")})");
                Net.Send(new ItemPickupDenied { Id = m.Id, Reason = deny.Value }, Target.ToPeer(ctx.Sender));
                return;
            }
            MarkTaken(m.Id, ctx.Sender);
            Ledger.Record(m.Id, LedgerKind.ItemTaken);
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
                    Settle(p);
                }
                return;
            }
            var ni = InteractScope.Resolve<NetItem>(m.Id);
            if (ni != null && ni.LocallyTaken) return;
            RemoveWorldCopy(m.Id, ni);
        }

        private static void RemoveWorldCopy(NetId id, NetItem ni)
        {
            if (ni == null) { Ledger.ApplyLater(id, LedgerKind.ItemTaken); return; }
            var item = ni.ItemObject != null ? ni.ItemObject.itemData : null;
            if (item != null && item.inventory != null) { Replicator.Unregister(ni); return; }
            RecoveryLocker.ForgetPickedUp(item);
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
            CtLog.Info($"[Items] host refused my pickup of {p.Item?.prefabName} {m.Id}: {m.Reason}{(m.Reason != DenyReason.NotAllowed ? ", item removed" : "")}");
            UndoPickup(p.Item, p.Obj, m.Reason != DenyReason.NotAllowed, p.Where);
        }

        private static void Settle(PendingPickup p)
        {
            if (p.Obj != null) { p.Obj.LocallyTaken = false; Replicator.Unregister(p.Obj); }
            if (!p.Dropped || p.Item == null || p.Item.inventory != null) return;
            var drop = DropObject(p.Item);
            if (drop != null && !EquipmentLockers.InLocker(drop.gameObject)) AnnounceDrop(p.Item, drop);
        }

        private static void UndoPickup(Item item, NetItem ni, bool destroy, WorldPlacement where)
        {
            var inv = Inventory.instance;
            using (Net.Suppress())
            {
                try
                {
                    if (inv != null && item != null) BagItems.TakeOut(inv, item, keepObject: !destroy && FixesOn);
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
        }


        internal static void AfterDropIntoWorld(Inventory inv, Item item)
        {
            if (!Net.Active || Net.Suppressed || item == null || inv != Inventory.instance) return;
            if (LocalHandMoveDepth > 0 || GrenadeThrowers.InFlight(item)) return;
            var drop = DropObject(item);
            if (drop == null) return;
            var held = drop.GetComponent<NetItem>();
            if (held != null && held.IsRegistered && _pending.TryGetValue(held.Id, out var p) && p.Obj == held)
            {
                p.Dropped = true;
                return;
            }
            if (EquipmentLockers.KeepLocal(item, drop.gameObject)) return;
            AnnounceDrop(item, drop);
        }

        private static void AnnounceDrop(Item item, Item_Object drop)
        {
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
            if (json != null && System.Text.Encoding.UTF8.GetByteCount(json) > ReplLimits.MaxExtraBytes - 512)
            {
                CtLog.Warn($"[Items] {prefab}: item data is {json.Length} chars, too big to share: announced without it");
                json = "";
            }
            w.WriteJson(json);
            ushort lvl = InteractScope.LevelFor(t);
            if (lvl != LevelSpace.NoLevel && LevelSpace.TryGetLevel(lvl, out var lt)) vel = lt.InverseTransformVector(vel);
            w.WriteHalfVector3(vel);
        }

        internal static bool AnnounceRuntime(GameObject go, byte authority)
        {
            if (!Net.Active || go == null) return false;
            if ((go.GetComponent<Item_Object>() == null || Game.Entities.HopperThief.IsLiveThief(go)) && go.GetComponent<AIGameEntity>() != null) return false;
            if (ArtifactAltar.IsLocalOnly(go) || GrenadeThrowers.InFlight(go.GetComponent<Item_Object>()?.itemData)) return true;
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
                io = InteractScope.SpawnItem(asset, pos, rot, InteractScope.LevelParent(info.Level));
                ApplyItemJson(io, prefab, json);
                KillIfDead(io, prefab);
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

        internal static void ApplyItemJson(Item_Object io, string prefab, string json)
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

        private static void KillIfDead(Item_Object io, string prefab)
        {
            if (io.itemData == null || !io.itemData.GetBoolDataString("dead")) return;
            var ge = io.GetComponent<GameEntity>();
            if (ge == null || ge.dead) return;
            try { ge.Kill("", new Damageable.DamageInfo { quiet = true }); }
            catch (Exception e) { CtLog.Warn("[Items] dead " + prefab + ": " + e.Message); }
        }

        private static void ItemDespawn(GameObject go)
        {
            if (go == null) return;
            var ni = go.GetComponent<NetItem>();
            if (ni != null && ni.ItemObject != null && ni.ItemObject.itemData != null && ni.ItemObject.itemData.inventory != null)
            {
                Replicator.Unregister(ni);
                return;
            }
            UnityEngine.Object.Destroy(go);
        }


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
            if (Replicator.TryGet(id, out var dying)) Replicator.Unregister(dying);
            if (Net.IsHost)
            {
                MarkTaken(id, Net.LocalPeer);
                Ledger.Record(id, LedgerKind.ItemTaken);
                Net.Send(new ItemRemoved { Id = id }, Target.Others);
                if (id.IsDynamic) NetSpawner.Despawn(id);
            }
            else Net.Send(new ItemRemoved { Id = id }, Target.Host);
        }

        internal static void AfterWorldItemEaten(NetId id)
        {
            if (id.IsNone || !Net.Active) return;
            if (Net.IsHost)
            {
                if (_taken.ContainsKey(id)) return;
                MarkTaken(id, Net.LocalPeer);
                Ledger.Record(id, LedgerKind.ItemTaken);
                if (!id.IsDynamic) Net.Send(new ItemRemoved { Id = id }, Target.Others);
            }
            else Net.Send(new ItemRemoved { Id = id }, Target.Host);
        }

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
                MarkTaken(m.Id, ctx.Sender);
                Ledger.Record(m.Id, LedgerKind.ItemTaken);
                Net.Send(new ItemRemoved { Id = m.Id }, Target.Others);
                if (m.Id.IsDynamic) NetSpawner.Despawn(m.Id);
            }
            else if (!ctx.FromHost) return;
            if (ni == null) { Ledger.ApplyLater(m.Id, LedgerKind.ItemTaken); return; }
            if (SharedGrenades.Detonate(ni)) return;
            RemoveWorldCopy(m.Id, ni);
        }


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
                if (go.GetComponent<Item_Object>() == null && go.GetComponent<AIGameEntity>() != null) { _adopt.RemoveAt(i); continue; }
                if (EquipmentLockers.SkipAdopt(go)) { _adopt.RemoveAt(i); continue; }
                if (Time.frameCount <= frame) continue;
                if (ArtifactAltar.IsLocalOnly(go)) { _adopt.RemoveAt(i); continue; }
                if (go.GetComponent<NetAnchor>() != null) { _adopt.RemoveAt(i); continue; }
                var nb = go.GetComponent<NetBody>();
                if (nb != null && (nb.IsRegistered || (nb is NetItem ni && (ni.LocalOrigin || ni.LocallyTaken)))) { _adopt.RemoveAt(i); continue; }
                var en = Game.Entities.EntityNet.Of(go.GetComponent<GameEntity>());
                if (en != null && en.IsRegistered) { _adopt.RemoveAt(i); continue; }
                var io = go.GetComponent<Item_Object>();
                if (io != null && io.itemData != null && io.itemData.inventory != null) { _adopt.RemoveAt(i); continue; }
                ushort level = LevelSpace.LevelOf(go.transform);
                if (level == LevelSpace.NoLevel && !Game.World.SceneWorld.Applies) { _adopt.RemoveAt(i); continue; }
                if (level == LevelSpace.NoLevel ? !Game.World.SceneWorld.Indexed : !StaticIds.IsIndexed(level))
                {
                    if (Time.time - time > 15f) _adopt.RemoveAt(i);
                    continue;
                }
                _adopt.RemoveAt(i);
                if (StaticIds.TryGet(go.transform, out var sid) && sid.IsStatic)
                {
                    StaticObjects.RegisterStatic(go, sid);
                    continue;
                }
                if (Game.Entities.HopperThief.IsLiveThief(go))
                {
                    if (supp) UnityEngine.Object.Destroy(go);
                    else Game.Entities.HopperThief.AnnounceLanded(go);
                    continue;
                }
                if (Net.IsHost) AnnounceRuntime(go, NetConst.HostPeer);
                else if (supp) UnityEngine.Object.Destroy(go);
                else AnnounceRuntime(go, Net.LocalPeer);
            }
        }

        internal static void TickPending()
        {
            if (_pending.Count == 0) return;
            List<NetId> stale = null;
            foreach (var kv in _pending)
            {
                if (Time.time - kv.Value.Time <= 6f) continue;
                if (!kv.Value.Rechecked)
                {
                    kv.Value.Rechecked = true;
                    kv.Value.Time = Time.time;
                    Net.Send(new ItemPickupRequest { Id = kv.Key, Recheck = true }, Target.Host);
                    continue;
                }
                (stale ?? (stale = new List<NetId>())).Add(kv.Key);
            }
            if (stale == null) return;
            foreach (var id in stale)
            {
                var p = _pending[id];
                _pending.Remove(id);
                Settle(p);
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
