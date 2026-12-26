using System;
using System.Collections.Generic;
using ClimbTogether.Game.Players;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Economy.CoopPerks
{
    [Serializable]
    public class PerkModule_EntangledPouch : CoopPerkModule
    {
        private sealed class PendingPut { public string Prefab, Json; public float At; public Item Item; public bool Cancelled; }

        internal static readonly AccessTools.FieldRef<Inventory, List<Inventory.Pouch>> Pouches = AccessTools.FieldRefAccess<Inventory, List<Inventory.Pouch>>("pouches");
        internal static readonly AccessTools.FieldRef<Item, float> WeightMult = AccessTools.FieldRefAccess<Item, float>("currentWeightMult");
        private static readonly System.Reflection.FieldInfo _centreLocator = AccessTools.Field(typeof(Inventory), "inventoryCenterLocator");
        internal static float BagItemScale = 0.6f;

        private const float ShellRadius = 1.6f;

        internal static PerkModule_EntangledPouch Local;
        internal static int Syncing;

        private Inventory _inv;
        private PouchZone _zone;
        private readonly List<Item> _items = new List<Item>();
        private readonly Dictionary<Item, uint> _uidOf = new Dictionary<Item, uint>();
        private readonly Dictionary<Item, Vector3> _pinned = new Dictionary<Item, Vector3>();
        private readonly Dictionary<uint, PendingPut> _puts = new Dictionary<uint, PendingPut>();
        private readonly Dictionary<uint, Item> _takes = new Dictionary<uint, Item>();
        private readonly Dictionary<Item, uint> _pendingTok = new Dictionary<Item, uint>();
        private readonly List<(Item item, uint uid)> _removed = new List<(Item, uint)>();
        private readonly HashSet<Item> _refusedShown = new HashSet<Item>();
        private readonly HashSet<uint> _expired = new HashSet<uint>();
        private Action<Item> _onGone;
        private uint _nextToken = 1;
        private bool _dirty = true;
        private float _nextCheck;

        internal bool Ready => _zone != null && _inv != null;
        internal IReadOnlyList<Item> Items => _items;
        internal Vector3 CentreLocal => _zone != null ? _zone.Centre : Vector3.forward * ShellRadius;
        internal string DescribeZone() => _zone != null ? _zone.Describe() : "no zone";

        public override void Initialize(Perk p, bool firstTime)
        {
            base.Initialize(p, firstTime);
            if (p != null) Local = this;
            _dirty = true;
        }

        public override void Update()
        {
            base.Update();
            if (Owner == null || Player == null || Player != ENT_Player.GetPlayer()) return;
            Local = this;
            if (!CoopPerkConfig.Enabled) { Teardown(); return; }
            var inv = Inventory.instance;
            if (inv == null || inv.bagHandler == null || inv.itemRoot == null) return;
            if (_inv != inv || _zone == null || !_zone.Alive) { Teardown(); Build(inv); _dirty = true; }
            if (_zone == null) return;
            ProcessRemoved();
            ExpirePending();
            if (!_dirty && Time.time >= _nextCheck) { _dirty = true; _zone.RefreshHoles(); }
            _zone.TickPaint(Inventory.IsShowingInventory());
            if (_dirty && !Spectator.IsOutOfPlay(Player)) Rebuild();
        }

        internal void OnState(EntangledStateMsg m)
        {
            _dirty = true;
            if (m.AckPeer != Net.LocalPeer) return;
            switch (m.Ack)
            {
                case EntangledAck.PutOk:
                    if (_puts.TryGetValue(m.AckToken, out var done))
                    {
                        _puts.Remove(m.AckToken);
                        Confirm(done, m.AckUid);
                    }
                    else if (_expired.Remove(m.AckToken))
                    {
                        CtLog.Info($"[CoopPerks] Entangled Pouch: late answer for item {m.AckUid}, the item already went back to the bag: taking it out of the pouch");
                        EntangledStore.Take(m.AckUid);
                    }
                    break;
                case EntangledAck.PutRejected:
                    _expired.Remove(m.AckToken);
                    if (_puts.TryGetValue(m.AckToken, out var put))
                    {
                        _puts.Remove(m.AckToken);
                        Refuse(put);
                        Notices.Toast("The Entangled Pouch refused that item.", NoticeKind.Error);
                    }
                    break;
                case EntangledAck.TakeOk:
                    _takes.Remove(m.AckUid);
                    break;
                case EntangledAck.TakeRejected:
                    if (_takes.TryGetValue(m.AckUid, out var item))
                    {
                        _takes.Remove(m.AckUid);
                        DestroyTaken(item);
                        Notices.Toast("Someone else took it first.", NoticeKind.Error);
                    }
                    break;
            }
        }

        internal void ResetView()
        {
            foreach (var put in new List<PendingPut>(_puts.Values)) Refuse(put);
            _puts.Clear(); _takes.Clear(); _removed.Clear(); _pendingTok.Clear(); _expired.Clear();
            _dirty = true;
        }

        private void Confirm(PendingPut put, uint uid)
        {
            var item = put.Item;
            if (item == null) return;
            _pendingTok.Remove(item);
            if (put.Cancelled)
            {
                if (item.hasBeenDestroyed)
                {
                    CtLog.Info($"[CoopPerks] Entangled Pouch: {put.Prefab} was used up before the host answered: taking it out of the pouch");
                    EntangledStore.Take(uid);
                    return;
                }
                _takes[uid] = item;
                CtLog.Info($"[CoopPerks] Entangled Pouch: {item.prefabName} was taken back before the host answered");
                EntangledStore.Take(uid);
                return;
            }
            if (!item.hasBeenDestroyed && _items.Contains(item)) _uidOf[item] = uid;
        }

        private void Refuse(PendingPut put)
        {
            var item = put.Item;
            if (item != null) _pendingTok.Remove(item);
            if (item == null || item.hasBeenDestroyed) { if (!put.Cancelled) ReturnToBag(put.Prefab, put.Json); return; }
            if (put.Cancelled) return;
            Eject(item);
        }

        private void Eject(Item item)
        {
            Unhook(item);
            _items.Remove(item);
            WeightMult(item) = 1f;
            var drop = item.GetDropObject(false);
            if (drop != null)
            {
                drop.transform.localScale = Vector3.one;
                if (_zone != null) drop.transform.localPosition = _zone.PushOut(drop.transform.localPosition);
            }
            ApplyWeights();
            _inv?.CalculateEncumberance(false);
        }

        private void Build(Inventory inv)
        {
            try
            {
                var bh = inv.bagHandler;
                Vector3 centreLocator = Vector3.forward * ShellRadius;
                if (_centreLocator?.GetValue(inv) is Transform loc && loc != null) centreLocator = inv.itemRoot.InverseTransformPoint(loc.position);
                _zone = new PouchZone(inv.itemRoot, bh, centreLocator);
                _inv = inv;
                _onGone = OnMirrorGone;
                CtLog.Info("[CoopPerks] Entangled Pouch area added to the bag: " + _zone.Describe());
            }
            catch (Exception e) { CtLog.Warn("[CoopPerks] Entangled Pouch: " + e.Message); Teardown(); }
        }

        private void Teardown()
        {
            foreach (var it in new List<Item>(_items)) { Unhook(it); DestroyLocal(it); }
            _items.Clear();
            _uidOf.Clear();
            _pinned.Clear();
            _pendingTok.Clear();
            _refusedShown.Clear();
            _zone?.Destroy();
            _zone = null; _inv = null;
        }

        internal bool CanAccept(Item item, out string why)
        {
            why = null;
            if (item == null || _zone == null || !CoopPerkConfig.Enabled) { why = "no pouch"; return false; }
            if (!item.pocketable || !item.pouchable) { why = "too large"; return false; }
            if (_items.Count >= EntangledStore.Capacity) { why = "the pouch is full"; return false; }
            why = EntangledStore.Refusal(item.prefabName, item);
            return why == null;
        }

        internal void AfterPushApart(Inventory inv)
        {
            if (inv != _inv || _zone == null) return;
            HoldInPlace();
            if (Syncing > 0 || Spectator.IsOutOfPlay(Player)) return;
            var vanilla = Pouches(inv);
            _scan.Clear();
            _scan.AddRange(inv.bagItems);
            foreach (var it in _scan)
            {
                if (it == null || it.hasBeenDestroyed || _items.Contains(it)) continue;
                var drop = it.GetDropObject(false);
                if (drop == null || !drop.gameObject.activeSelf) continue;
                if (!_zone.Inside(drop.transform.localPosition)) { _refusedShown.Remove(it); continue; }
                bool pouched = false;
                if (vanilla != null) foreach (var p in vanilla) if (p != null && p.pouchItems.Contains(it)) { pouched = true; break; }
                if (pouched) continue;
                if (CanAccept(it, out string why)) { StartPut(it); _refusedShown.Remove(it); continue; }
                drop.transform.localPosition = _zone.PushOut(drop.transform.localPosition);
                if (!IsLiveHopper(it) && _refusedShown.Add(it)) Notices.Toast("Entangled Pouch: " + why + ".", NoticeKind.Error);
            }
        }

        private readonly List<Item> _scan = new List<Item>();

        private static bool IsLiveHopper(Item item)
        {
            if (item.executionModules == null || item.GetBoolDataString("dead")) return false;
            foreach (var m in item.executionModules) if (m is ItemExecutionModule_Denizen_Eater) return true;
            return false;
        }

        private void HoldInPlace()
        {
            float dt = Time.deltaTime;
            foreach (var it in _items)
            {
                var drop = it?.GetDropObject(false);
                if (drop == null || !_pinned.TryGetValue(it, out var at)) continue;
                if (!drop.gameObject.activeSelf) drop.gameObject.SetActive(true);
                var t = drop.transform;
                t.localPosition = at;
                t.localRotation = _zone.Facing(at, it.upDirection);
                t.localScale = Vector3.Lerp(t.localScale, Vector3.one * BagItemScale * Mathf.Max(0.01f, it.inventoryScale), dt * 6f);
            }
        }

        private void OnMirrorGone(Item item)
        {
            if (Syncing > 0 || item == null) return;
            if (_pendingTok.TryGetValue(item, out uint token))
            {
                _pendingTok.Remove(item);
                if (_puts.TryGetValue(token, out var put)) put.Cancelled = true;
                Unhook(item);
                _items.Remove(item);
                WeightMult(item) = 1f;
                var d = item.GetDropObject(false);
                if (d != null) d.transform.localScale = Vector3.one;
                ApplyWeights();
                return;
            }
            if (!_uidOf.TryGetValue(item, out uint uid)) return;
            Unhook(item);
            _uidOf.Remove(item);
            _items.Remove(item);
            WeightMult(item) = 1f;
            var drop = item.GetDropObject(false);
            if (drop != null) drop.transform.localScale = Vector3.one;
            _removed.Add((item, uid));
        }

        private void Hook(Item item)
        {
            item._OnPickupAction -= _onGone;
            item._OnClearDropObject -= _onGone;
            item._OnPickupAction += _onGone;
            item._OnClearDropObject += _onGone;
        }

        private void Unhook(Item item)
        {
            if (item == null) return;
            _pinned.Remove(item);
            if (_onGone == null) return;
            item._OnPickupAction -= _onGone;
            item._OnClearDropObject -= _onGone;
        }

        private void StartPut(Item item)
        {
            if (item == null || item.hasBeenDestroyed || InAHand(item) || _items.Contains(item)) return;
            Game.Players.ItemSkins.Keep(item);
            string json = "";
            try { json = item.GetSaveInfo().data ?? ""; } catch (Exception e) { CtLog.Warn("[CoopPerks] pouch item json: " + e.Message); }
            uint token = _nextToken++;
            var putDrop = item.GetDropObject(false);
            var disk = putDrop != null && _zone != null ? _zone.ToDisk(putDrop.transform.localPosition) : Vector2.zero;
            _puts[token] = new PendingPut { Prefab = item.prefabName, Json = json, At = Time.unscaledTime, Item = item };
            _pendingTok[item] = token;
            if (putDrop != null) _pinned[item] = putDrop.transform.localPosition;
            _items.Add(item);
            Hook(item);
            ApplyWeights();
            _inv?.CalculateEncumberance(false);
            CtLog.Info($"[CoopPerks] Entangled Pouch: putting {item.prefabName} in");
            EntangledStore.Put(token, item.prefabName, json, disk);
        }

        private void ProcessRemoved()
        {
            if (_removed.Count == 0) return;
            var list = new List<(Item, uint)>(_removed);
            _removed.Clear();
            foreach (var (item, uid) in list)
            {
                if (item == null || (item.hasBeenDestroyed && Spectator.IsOutOfPlay(Player))) continue;
                _takes[uid] = item;
                CtLog.Info($"[CoopPerks] Entangled Pouch: {(item.hasBeenDestroyed ? $"{item.prefabName} was used up straight from the pouch" : $"taking {item.prefabName} out")}");
                EntangledStore.Take(uid);
            }
            ApplyWeights();
            _dirty = true;
        }

        private void ExpirePending()
        {
            if (_puts.Count == 0) return;
            float now = Time.unscaledTime;
            List<uint> late = null;
            foreach (var kv in _puts) if (now - kv.Value.At > 10f) (late ??= new List<uint>()).Add(kv.Key);
            if (late == null) return;
            foreach (var t in late)
            {
                var put = _puts[t];
                _puts.Remove(t);
                CtLog.Warn($"[CoopPerks] Entangled Pouch: no answer for {put.Prefab}, returning it to the bag");
                _expired.Add(t);
                Refuse(put);
            }
        }

        private void Rebuild()
        {
            _dirty = false;
            _nextCheck = Time.time + 1f;
            if (_zone == null || _inv == null) return;
            var want = new List<EntangledEntry>();
            if (EntangledStore.HaveState)
                foreach (var e in EntangledStore.View)
                {
                    if (_takes.ContainsKey(e.Uid)) continue;
                    want.Add(e);
                }
            var wantIds = new HashSet<uint>();
            foreach (var e in want) wantIds.Add(e.Uid);

            var byUid = new Dictionary<uint, Item>();
            var pending = new List<Item>();
            bool changed = false;
            Syncing++;
            try
            {
                foreach (var it in new List<Item>(_items))
                {
                    if (it == null || it.hasBeenDestroyed) { _items.Remove(it); if (it != null) { _uidOf.Remove(it); _pendingTok.Remove(it); _pinned.Remove(it); } changed = true; continue; }
                    if (_pendingTok.ContainsKey(it)) { pending.Add(it); continue; }
                    if (_uidOf.TryGetValue(it, out uint uid) && wantIds.Contains(uid) && !byUid.ContainsKey(uid)) { byUid[uid] = it; continue; }
                    _items.Remove(it);
                    _uidOf.Remove(it);
                    Unhook(it);
                    DestroyLocal(it);
                    changed = true;
                }
                foreach (var e in want)
                {
                    if (byUid.ContainsKey(e.Uid)) continue;
                    var item = Interact.ItemFactory.Create(e.Prefab, e.Json);
                    if (item == null) continue;
                    var at = _zone.FromDisk(e.U, e.V);
                    _inv.AddItemToInventoryScreen(at, item, true, false, false);
                    _pinned[item] = at;
                    _uidOf[item] = e.Uid;
                    byUid[e.Uid] = item;
                    Hook(item);
                    changed = true;
                }
                var order = new List<Item>();
                foreach (var e in want) if (byUid.TryGetValue(e.Uid, out var it)) order.Add(it);
                order.AddRange(pending);
                if (_items.Count != order.Count) changed = true;
                for (int i = 0; i < order.Count && !changed; i++) if (_items[i] != order[i]) changed = true;
                if (changed)
                {
                    _items.Clear();
                    _items.AddRange(order);
                    ApplyWeights();
                    _inv.CalculateEncumberance(false);
                }
            }
            catch (Exception e) { CtLog.Warn("[CoopPerks] Entangled Pouch sync: " + e.Message); }
            finally { Syncing--; }
        }

        private void ApplyWeights()
        {
            for (int i = 0; i < _items.Count; i++) if (_items[i] != null) WeightMult(_items[i]) = i == 0 ? 1f : 0f;
        }

        private void ReturnToBag(string prefab, string json)
        {
            var inv = Inventory.instance;
            var item = Interact.ItemFactory.Create(prefab, json);
            if (inv == null || item == null) return;
            Syncing++;
            try
            {
                var at = _zone != null ? _zone.PushOut(_zone.Centre) : new Vector3(0f, 0f, 1f);
                inv.AddItemToInventoryScreen(at, item, true, false, true);
            }
            catch (Exception e) { CtLog.Warn("[CoopPerks] pouch return: " + e.Message); }
            finally { Syncing--; }
        }

        private static void DestroyLocal(Item item)
        {
            if (item == null || item.hasBeenDestroyed) return;
            Syncing++;
            try { item.Destroy(); }
            catch (Exception e) { CtLog.Debug("[CoopPerks] pouch item destroy: " + e.Message); }
            finally { Syncing--; }
        }

        private static bool InAHand(Item item)
        {
            var inv = Inventory.instance;
            if (inv?.itemHands != null) foreach (var h in inv.itemHands) if (h?.currentItem == item) return true;
            return false;
        }

        private static void DestroyTaken(Item item)
        {
            var inv = Inventory.instance;
            if (inv?.itemHands != null)
                for (int h = 0; h < inv.itemHands.Length; h++)
                    if (inv.itemHands[h]?.currentItem == item) { inv.DestroyItemInHand(h); return; }
            DestroyLocal(item);
        }

        internal void MarkDirty() => _dirty = true;

        internal bool IsMirror(Item item) => item != null && _items.Contains(item);

        internal IEnumerable<Item> Mirrors => _items;

        public override void OnDestroy(Perk p)
        {
            Teardown();
            if (Local == this) Local = null;
            base.OnDestroy(p);
        }

        public override string GetCounterString()
        {
            if (_zone == null) return "";
            return _items.Count + "/" + EntangledStore.Capacity;
        }
    }

    internal sealed class PouchZone
    {
        private const float ShellRadius = 1.6f;
        private const float BackRadius = 1.68f;
        private const float RimGap = 0f;
        private const float OuterGap = 0f;
        private const float ArcFrom = -4f;
        private const float ArcTo = 62f;
        private const float HolePad = 0f;
        private const float RimWidth = 0.45f;
        private const float OuterRingAt = 0.993f;
        private const int TexWidth = 384;

        private readonly Transform _root;
        private readonly Bag_Handler _bag;
        private readonly Vector3 _axis, _right, _up;
        private readonly float _bagAngle, _thIn, _thOut;
        private readonly List<(Vector3 dir, float rho)> _holes = new List<(Vector3, float)>();
        private readonly List<(Vector3 dir, float rho)> _scratch = new List<(Vector3, float)>();
        private readonly GameObject _go;
        private readonly SpriteRenderer _sr;
        private Material _mat;
        private Texture2D _tex;
        private Sprite _sprite;
        private string _holeKey;

        private sealed class PaintJob
        {
            public Vector3 Centre, Right, Up;
            public float XMin, XMax, YMin, YMax, Pix, PixDeg;
            public int Width, Height, Row;
            public Color32[] Pixels;
        }

        private const double OpenPaintMs = 4.0, HiddenPaintMs = 1.0;
        private static readonly Color Fill = new Color(0.36f, 0.12f, 0.55f, 0.16f), Rim = new Color(0.62f, 0.40f, 0.80f, 0.55f);
        private readonly System.Diagnostics.Stopwatch _paintClock = new System.Diagnostics.Stopwatch();
        private PaintJob _job;

        internal Vector3 Centre { get; private set; }
        internal bool Alive => _go != null;

        internal PouchZone(Transform root, Bag_Handler bag, Vector3 locator)
        {
            _root = root;
            _bag = bag;
            _axis = locator.sqrMagnitude > 1e-4f ? locator.normalized : Vector3.forward;
            var right = Vector3.Cross(Vector3.up, _axis);
            _right = right.sqrMagnitude > 1e-6f ? right.normalized : Vector3.right;
            _up = Vector3.Cross(_axis, _right).normalized;
            _bagAngle = BagAngle(root, bag, _axis);
            _thIn = _bagAngle + RimGap;
            _thOut = Mathf.Max(_thIn + 8f, OuterAngle(bag, _bagAngle) - OuterGap);
            _go = new GameObject("CT_EntangledPouchZone");
            _go.layer = bag.backgroundCircle != null ? bag.backgroundCircle.gameObject.layer : root.gameObject.layer;
            _go.transform.SetParent(root, false);
            _sr = _go.AddComponent<SpriteRenderer>();
            var shader = Shader.Find("Sprites/Default");
            if (shader != null) { _mat = new Material(shader); _sr.sharedMaterial = _mat; }
            if (bag.backgroundCircle != null)
            {
                _sr.sortingLayerID = bag.backgroundCircle.sortingLayerID;
                _sr.sortingOrder = bag.backgroundCircle.sortingOrder;
            }
            RefreshHoles();
        }

        private static float BagAngle(Transform root, Bag_Handler bag, Vector3 axis)
        {
            var bc = bag.backgroundCircle;
            if (bc == null) return 33f;
            var rim = bag.transform.TransformPoint(bc.transform.localPosition + Vector3.right * Mathf.Abs(bag.backgroundCircleSize));
            var eye = bag.bagCamera != null ? root.InverseTransformPoint(bag.bagCamera.transform.position) : Vector3.zero;
            float a = Vector3.Angle(root.InverseTransformPoint(rim) - eye, axis);
            return a > 5f && a < 80f ? a : 33f;
        }

        private static float OuterAngle(Bag_Handler bag, float bagAngle)
        {
            var tr = bag.transform.Find("Inventory_Frame_Outer");
            var sr = tr != null ? tr.GetComponent<SpriteRenderer>() : null;
            if (sr == null || sr.sprite == null || bag.bagCamera == null) return bagAngle * 1.5f;
            float dist = Vector3.Distance(bag.bagCamera.transform.position, tr.position);
            float ring = OuterRingAt * sr.sprite.textureRect.width * 0.5f / Mathf.Max(1f, sr.sprite.pixelsPerUnit) * Mathf.Abs(tr.lossyScale.x);
            float a = Mathf.Atan2(ring, dist) * Mathf.Rad2Deg;
            return a > bagAngle + 5f && a < 85f ? a : bagAngle * 1.5f;
        }

        internal string Describe() => $"rings {_thIn:0.0}-{_thOut:0.0} deg, arc {ArcFrom:0}-{ArcTo:0} deg, holes {_holes.Count}, centre {Centre}";

        private float Phi(Vector3 d) => Mathf.Atan2(Vector3.Dot(d, _up), Vector3.Dot(d, _right)) * Mathf.Rad2Deg;

        private Vector3 Dir(float th, float ph)
        {
            float t = th * Mathf.Deg2Rad, p = ph * Mathf.Deg2Rad;
            return (_axis * Mathf.Cos(t) + (_right * Mathf.Cos(p) + _up * Mathf.Sin(p)) * Mathf.Sin(t)).normalized;
        }

        private static Vector3 Tilt(Vector3 from, Vector3 toward, float degrees)
        {
            var ax = Vector3.Cross(from, toward);
            if (ax.sqrMagnitude < 1e-6f) return from;
            return (Quaternion.AngleAxis(degrees, ax.normalized) * from).normalized;
        }

        private float SignedDist(Vector3 d)
        {
            float th = Vector3.Angle(d, _axis);
            float sd = Mathf.Min(th - _thIn, _thOut - th);
            float s = Mathf.Sin(th * Mathf.Deg2Rad);
            float ph = Phi(d);
            sd = Mathf.Min(sd, Mathf.Min(ph - ArcFrom, ArcTo - ph) * s);
            foreach (var h in _holes) sd = Mathf.Min(sd, Vector3.Angle(d, h.dir) - h.rho);
            return sd;
        }

        private bool TryViewport(Vector3 d, out Vector2 at, out Vector2 halfTan)
        {
            var cam = _bag.bagCamera;
            float ty = Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad);
            halfTan = new Vector2(ty * cam.aspect, ty);
            at = default;
            if (d.z <= 0.01f) return false;
            at = new Vector2(0.5f + d.x / (2f * halfTan.x * d.z), 0.5f + d.y / (2f * halfTan.y * d.z));
            return true;
        }

        private float ScreenSlack(Vector3 d)
        {
            var cam = _bag.bagCamera;
            if (cam == null) return 90f;
            if (!TryViewport(d, out var vp, out _)) return -90f;
            float fy = cam.fieldOfView, fx = fy * cam.aspect;
            return Mathf.Min(Mathf.Min(vp.x - 0.02f, 0.98f - vp.x) * fx, Mathf.Min(vp.y - 0.04f, 0.97f - vp.y) * fy);
        }

        private Vector3 OnScreen(Vector3 d)
        {
            if (_bag.bagCamera == null) return d;
            if (!TryViewport(d, out var vp, out var halfTan)) return Centre.normalized;
            float x = Mathf.Clamp(vp.x, 0.02f, 0.98f), y = Mathf.Clamp(vp.y, 0.04f, 0.97f);
            if (Mathf.Approximately(x, vp.x) && Mathf.Approximately(y, vp.y)) return d;
            return new Vector3((x - 0.5f) * 2f * halfTan.x, (y - 0.5f) * 2f * halfTan.y, 1f).normalized;
        }

        private Vector3 Contain(Vector3 d)
        {
            for (int k = 0; k < 4; k++)
            {
                d = Dir(Mathf.Clamp(Vector3.Angle(d, _axis), _thIn, _thOut), Mathf.Clamp(Phi(d), ArcFrom, ArcTo));
                foreach (var h in _holes)
                    if (Vector3.Angle(d, h.dir) < h.rho)
                        d = Tilt(h.dir, Vector3.Angle(d, h.dir) < 0.01f ? h.dir + _up : d, h.rho);
                d = OnScreen(d);
            }
            return d * ShellRadius;
        }

        internal bool Inside(Vector3 local) => local.sqrMagnitude > 1e-6f && SignedDist(local.normalized) > 1f && ScreenSlack(local.normalized) > 0f;

        internal Vector3 PushOut(Vector3 local)
        {
            var d = local.sqrMagnitude > 1e-6f ? local.normalized : Centre.normalized;
            return Dir(_bagAngle * 0.65f, Mathf.Clamp(Phi(d), ArcFrom, ArcTo)) * ShellRadius;
        }

        internal Vector2 ToDisk(Vector3 local)
        {
            if (local.sqrMagnitude < 1e-6f) return Vector2.zero;
            var d = local.normalized;
            float u = (Phi(d) - ArcFrom) / (ArcTo - ArcFrom) * 2f - 1f;
            float v = (Vector3.Angle(d, _axis) - _thIn) / (_thOut - _thIn) * 2f - 1f;
            return new Vector2(Mathf.Clamp(u, -1f, 1f), Mathf.Clamp(v, -1f, 1f));
        }

        internal Vector3 FromDisk(float u, float v)
        {
            float ph = Mathf.Lerp(ArcFrom, ArcTo, (Mathf.Clamp(u, -1f, 1f) + 1f) * 0.5f);
            float th = Mathf.Lerp(_thIn, _thOut, (Mathf.Clamp(v, -1f, 1f) + 1f) * 0.5f);
            return Contain(Dir(th, ph));
        }

        internal Quaternion Facing(Vector3 local, Vector3 itemUp)
        {
            var eye = _bag.bagCamera != null ? _root.InverseTransformPoint(_bag.bagCamera.transform.position) : Vector3.zero;
            var look = local - eye + Vector3.up * 0.5f;
            if (look.sqrMagnitude < 1e-6f) look = Centre;
            var face = Quaternion.LookRotation(look, Vector3.up);
            return itemUp.sqrMagnitude > 1e-6f ? face * Quaternion.LookRotation(itemUp) : face;
        }

        internal void RefreshHoles()
        {
            if (_holeKey != null && _bag.pouchRoot != null && !_bag.pouchRoot.gameObject.activeInHierarchy) return;
            _scratch.Clear();
            var cam = _bag.bagCamera;
            if (_bag.pouchRoot != null && cam != null)
                foreach (var sr in _bag.pouchRoot.GetComponentsInChildren<SpriteRenderer>(false))
                {
                    if (sr == null || !sr.enabled || sr.sprite == null) continue;
                    var to = sr.transform.position - cam.transform.position;
                    float dist = to.magnitude;
                    if (dist < 1e-3f) continue;
                    var tr = sr.sprite.textureRect;
                    float ext = Mathf.Max(tr.width * Mathf.Abs(sr.transform.lossyScale.x), tr.height * Mathf.Abs(sr.transform.lossyScale.y)) * 0.5f / Mathf.Max(1f, sr.sprite.pixelsPerUnit);
                    float rho = Mathf.Atan2(ext, dist) * Mathf.Rad2Deg;
                    if (rho > 30f) continue;
                    _scratch.Add((_root.InverseTransformDirection(to).normalized, rho + HolePad));
                }
            var key = new System.Text.StringBuilder();
            foreach (var h in _scratch) key.Append($"{h.dir.x:0.00},{h.dir.y:0.00},{h.dir.z:0.00},{h.rho:0.0};");
            if (key.ToString() == _holeKey) return;
            _holeKey = key.ToString();
            _holes.Clear();
            _holes.AddRange(_scratch);
            Survey();
            PlanPaint();
        }

        private void Survey()
        {
            const int nt = 24, np = 48;
            float best = float.MinValue;
            var bestDir = Dir((_thIn + _thOut) * 0.5f, (ArcFrom + ArcTo) * 0.5f);
            float dt = (_thOut - _thIn) / nt, dp = (ArcTo - ArcFrom) / np;
            for (int i = 0; i < nt; i++)
                for (int j = 0; j < np; j++)
                {
                    float th = _thIn + (i + 0.5f) * dt, ph = ArcFrom + (j + 0.5f) * dp;
                    var d = Dir(th, ph);
                    float slack = Mathf.Min(SignedDist(d), ScreenSlack(d));
                    if (slack > 0f && slack > best) { best = slack; bestDir = d; }
                }
            Centre = bestDir * ShellRadius;
        }

        private void PlanPaint()
        {
            _job = null;
            var c = Centre.normalized;
            var up = (_up - c * Vector3.Dot(_up, c)).normalized;
            var right = Vector3.Cross(up, c).normalized;
            float xmin = float.MaxValue, xmax = float.MinValue, ymin = float.MaxValue, ymax = float.MinValue;
            const int n = 32;
            for (int i = 0; i <= n; i++)
                for (int j = 0; j <= n; j++)
                {
                    var d = Dir(Mathf.Lerp(_thIn - 1f, _thOut + 1f, i / (float)n), Mathf.Lerp(ArcFrom - 1f, ArcTo + 1f, j / (float)n));
                    float z = Vector3.Dot(d, c);
                    if (z < 0.05f) continue;
                    var p = d * (BackRadius / z);
                    float x = Vector3.Dot(p, right), y = Vector3.Dot(p, up);
                    xmin = Mathf.Min(xmin, x); xmax = Mathf.Max(xmax, x); ymin = Mathf.Min(ymin, y); ymax = Mathf.Max(ymax, y);
                }
            float w = xmax - xmin, h = ymax - ymin;
            if (w <= 1e-4f || h <= 1e-4f) return;
            int tw = TexWidth, th = Mathf.Clamp(Mathf.RoundToInt(TexWidth * h / w), 32, 1024);
            float pix = w / tw;
            _job = new PaintJob
            {
                Centre = c, Right = right, Up = up, XMin = xmin, XMax = xmax, YMin = ymin, YMax = ymax,
                Pix = pix, PixDeg = pix / BackRadius * Mathf.Rad2Deg, Width = tw, Height = th,
            };
        }

        internal void TickPaint(bool open)
        {
            if (_job == null) return;
            double budget = open ? OpenPaintMs : _sprite == null ? HiddenPaintMs : 0.0;
            if (budget <= 0.0) return;
            _job.Pixels ??= new Color32[_job.Width * _job.Height];
            _paintClock.Restart();
            do PaintRow(_job, _job.Row++);
            while (_job.Row < _job.Height && _paintClock.Elapsed.TotalMilliseconds < budget);
            if (_job.Row < _job.Height) return;
            var done = _job;
            _job = null;
            FinishPaint(done);
        }

        private void PaintRow(PaintJob j, int y)
        {
            var start = j.Centre * BackRadius + j.Up * (j.YMin + (y + 0.5f) * j.Pix);
            for (int x = 0; x < j.Width; x++)
            {
                float sd = SignedDist((start + j.Right * (j.XMin + (x + 0.5f) * j.Pix)).normalized);
                float inside = Mathf.Clamp01(sd / j.PixDeg + 0.5f);
                if (inside <= 0f) continue;
                float ring = Mathf.Clamp01(1f - Mathf.Abs(sd - RimWidth * 0.5f) / (RimWidth * 0.5f + j.PixDeg * 0.5f));
                var col = Color.Lerp(Fill, Rim, ring);
                col.a *= inside;
                j.Pixels[y * j.Width + x] = col;
            }
        }

        private void FinishPaint(PaintJob j)
        {
            int tw = j.Width, th = j.Height;
            if (_tex == null || _tex.width != tw || _tex.height != th)
            {
                if (_tex != null) UnityEngine.Object.Destroy(_tex);
                _tex = new Texture2D(tw, th, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, name = "CT_EntangledPouchZone" };
            }
            _tex.SetPixels32(j.Pixels);
            _tex.Apply(false, false);
            if (_sprite != null) UnityEngine.Object.Destroy(_sprite);
            _sprite = Sprite.Create(_tex, new Rect(0, 0, tw, th), new Vector2(0.5f, 0.5f), 1f / j.Pix);
            _sprite.name = "CT_EntangledPouchZone";
            _sr.sprite = _sprite;
            _go.transform.localPosition = j.Centre * BackRadius + j.Right * ((j.XMin + j.XMax) * 0.5f) + j.Up * ((j.YMin + j.YMax) * 0.5f);
            _go.transform.localRotation = Quaternion.LookRotation(j.Centre, j.Up);
            _go.transform.localScale = Vector3.one;
        }

        internal void Destroy()
        {
            if (_go != null) UnityEngine.Object.Destroy(_go);
            if (_mat != null) UnityEngine.Object.Destroy(_mat);
            if (_sprite != null) UnityEngine.Object.Destroy(_sprite);
            if (_tex != null) UnityEngine.Object.Destroy(_tex);
        }
    }

    [HarmonyPatch(typeof(Inventory.Pouch), nameof(Inventory.Pouch.CanAddItemToPouch))]
    internal static class Patch_Pouch_CanAddItemToPouch_Entangled
    {
        private static bool Prefix(Item item, ref bool __result)
        {
            var l = PerkModule_EntangledPouch.Local;
            if (l == null || !l.IsMirror(item)) return true;
            __result = false;
            return false;
        }
    }

    [HarmonyPatch(typeof(ItemExecutionModule_Denizen_Eater), nameof(ItemExecutionModule_Denizen_Eater.Execute))]
    internal static class Patch_Denizen_Eater_Execute_Entangled
    {
        private static readonly AccessTools.FieldRef<ItemExecutionModule_Denizen_Eater, Item_Object> FoodTarget = AccessTools.FieldRefAccess<ItemExecutionModule_Denizen_Eater, Item_Object>("currentFoodTarget");

        internal static bool Running;

        private static void Prefix(ItemExecutionModule_Denizen_Eater __instance)
        {
            Running = true;
            var l = PerkModule_EntangledPouch.Local;
            var food = FoodTarget(__instance);
            if (l == null || food == null || !l.IsMirror(food.itemData)) return;
            FoodTarget(__instance) = null;
            __instance.eatTimer = 2f;
        }

        private static Exception Finalizer(Exception __exception) { Running = false; return __exception; }
    }

    [HarmonyPatch]
    internal static class Patch_Inventory_FoodSearch_Entangled
    {
        private static IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(Inventory), nameof(Inventory.GetItemByTag));
            yield return AccessTools.Method(typeof(Inventory), nameof(Inventory.GetRandomItem));
        }

        private static void Prefix(Inventory __instance, out List<Item> __state)
        {
            __state = null;
            var l = PerkModule_EntangledPouch.Local;
            if (!Patch_Denizen_Eater_Execute_Entangled.Running || l == null || __instance.bagItems == null) return;
            __state = __instance.bagItems;
            __instance.bagItems = __state.FindAll(it => !l.IsMirror(it));
        }

        private static Exception Finalizer(Inventory __instance, List<Item> __state, Exception __exception)
        {
            if (__state != null) __instance.bagItems = __state;
            return __exception;
        }
    }

    [HarmonyPatch(typeof(Inventory), "PushItemsApart")]
    internal static class Patch_Inventory_PushItemsApart_Entangled
    {
        private static void Prefix(Inventory __instance, out List<Item> __state)
        {
            __state = null;
            var l = PerkModule_EntangledPouch.Local;
            if (l == null || __instance.bagItems == null) return;
            foreach (var it in l.Mirrors)
            {
                if (it == null || !__instance.bagItems.Remove(it)) continue;
                (__state ??= new List<Item>()).Add(it);
            }
        }

        private static Exception Finalizer(Inventory __instance, List<Item> __state, Exception __exception)
        {
            if (__state != null && __instance.bagItems != null)
                foreach (var it in __state) if (!__instance.bagItems.Contains(it)) __instance.bagItems.Add(it);
            if (__exception == null) PerkModule_EntangledPouch.Local?.AfterPushApart(__instance);
            return __exception;
        }
    }

    [HarmonyPatch(typeof(ENT_Player.SaveData), nameof(ENT_Player.SaveData.SaveDataIntoClass))]
    internal static class Patch_PlayerSave_SkipEntangled
    {
        private struct Hidden { public Inventory Inv; public List<Item> Items; }

        [ThreadStatic] internal static int Saving;

        internal static void StripMirrors(Inventory inv)
        {
            var l = PerkModule_EntangledPouch.Local;
            if (l == null || inv == null || inv.bagItems == null) return;
            foreach (var it in l.Mirrors) inv.bagItems.Remove(it);
        }

        private static void Prefix(out Hidden __state)
        {
            __state = default;
            Saving++;
            var l = PerkModule_EntangledPouch.Local;
            var inv = Inventory.instance;
            if (l == null || inv == null) return;
            var items = new List<Item>(l.Mirrors);
            StripMirrors(inv);
            __state = new Hidden { Inv = inv, Items = items };
        }

        private static Exception Finalizer(Exception __exception, Hidden __state)
        {
            if (Saving > 0) Saving--;
            if (__state.Inv != null)
                foreach (var it in __state.Items) if (it != null && !it.hasBeenDestroyed && !__state.Inv.bagItems.Contains(it)) __state.Inv.bagItems.Add(it);
            return __exception;
        }
    }

    [HarmonyPatch(typeof(Inventory), nameof(Inventory.RescanInventory))]
    internal static class Patch_Inventory_Rescan_SkipEntangled
    {
        private static void Postfix(Inventory __instance)
        {
            if (Patch_PlayerSave_SkipEntangled.Saving > 0) Patch_PlayerSave_SkipEntangled.StripMirrors(__instance);
        }
    }

    [HarmonyPatch]
    internal static class Patch_PlayerLoad_KeepEntangled
    {
        private static IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(ENT_Player.SaveData), nameof(ENT_Player.SaveData.LoadDataIntoPlayer));
            yield return AccessTools.Method(typeof(Inventory), "ClearInventory");
        }

        private static void Prefix(out bool __state)
        {
            __state = PerkModule_EntangledPouch.Local != null;
            if (__state) PerkModule_EntangledPouch.Syncing++;
        }

        private static Exception Finalizer(Exception __exception, bool __state)
        {
            if (__state)
            {
                PerkModule_EntangledPouch.Syncing--;
                PerkModule_EntangledPouch.Local?.MarkDirty();
            }
            return __exception;
        }
    }
}
