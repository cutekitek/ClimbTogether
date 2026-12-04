using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    /// <summary>Client → host: this machine loaded the chamber of that UT_ChamberLoader (host: load yours too).</summary>
    [NetMessage(MsgIds.InteractBase + 33, RateLimit = 10)]
    public struct ChamberLoadRequest : INetMessage
    {
        public NetId Loader;
        public void Write(BitWriter w) => Loader.Write(w);
        public void Read(BitReader r) => Loader = NetId.Read(r);
    }

    /// <summary>
    /// Networked chambers (the roach bazaar: C_Roach_Bazaar_01 / C_Roach_Bazaar_Small_01 behind the manhole hatches
    /// "ENV_Bazaar_Entrance*" in many Silos / Pipeworks / Abyss / Nest levels and every Endless breakroom).
    /// <para>Vanilla: UT_ChamberLoader.LoadChamber instantiates a random chamber prefab (loader rng = level seed) at the
    /// hatch, outside the level hierarchy (parent null), inactive; EnterChamber teleports the local player into it,
    /// hides the world and activates it; LeaveChamber shows the world, teleports back and destroys it. So in a session
    /// the bazaar existed only on the machines whose player went in, it was in no LevelSpace level and had no static
    /// ids: the host never rolled stock for a client (clients skip the trader roll and wait for the host's stock), and
    /// even the host's own stock could not be published (the stall slots had no ids). Clients saw empty stalls.</para>
    /// <para>Now a bazaar chamber is a network level of its own: id <c>0xFFC0 | hash(loader static id)</c> (12-bit key
    /// 4032..4095, far above real level ids), registered in LevelSpace and indexed by StaticIds right after it is
    /// instantiated, before it ever runs Start (same hierarchy on every machine: same prefab and seed salt from the
    /// level-seeded loader rng). A client that loads it asks the host (<see cref="ChamberLoadRequest"/>); the host
    /// keeps its own copy <b>live</b> (active, Start rolls the stock → Bazaar publishes it) but out of the way, offset
    /// from the hatch, and never leaves/destroys it while the session runs. Positions inside an active chamber are
    /// chamber-local on the wire (<see cref="LevelSpace.Locate"/> wrapper), so a client standing in its bazaar is in
    /// the host's bazaar too: button presses pass the host's range checks, the host's barterer sees the items the
    /// client put on the counter, sold items are destroyed and bought items lose "unpurchased" for everybody through
    /// the normal item replication. Clients keep their chamber (deactivated on leave) so re-entering keeps the same
    /// stock.</para>
    /// </summary>
    public static class Chambers
    {
        private sealed class Rec
        {
            public UT_ChamberLoader Loader;
            public NetId LoaderId;
            public M_Chamber Chamber;
            public ushort Level;
            public Bounds Local;            // chamber-local bounds
            public bool LocalInside;        // the local player is in it (EnterChamber .. LeaveChamber)
            public bool HostShadow;         // host copy kept live for the others
        }

        /// <summary>Host: where its live copy of a chamber sits, relative to the hatch: away from the level stack, but
        /// within 5000 m (Manhattan) of the players, or CL_Prop deactivates the sale items.</summary>
        private static readonly Vector3 HostOffset = new Vector3(2000f, 0f, 0f);

        private static readonly AccessTools.FieldRef<UT_ChamberLoader, M_Chamber> Spawned = AccessTools.FieldRefAccess<UT_ChamberLoader, M_Chamber>("spawnedChamber");
        private static readonly AccessTools.FieldRef<UT_ChamberLoader, PcgRandom> LoaderRng = AccessTools.FieldRefAccess<UT_ChamberLoader, PcgRandom>("rng");
        private static readonly AccessTools.FieldRef<UT_ChamberLoader, Vector3> ExitPos = AccessTools.FieldRefAccess<UT_ChamberLoader, Vector3>("exitPlayerPosition");
        private static readonly AccessTools.FieldRef<UT_ChamberLoader, Quaternion> ExitRot = AccessTools.FieldRefAccess<UT_ChamberLoader, Quaternion>("exitPlayerRotation");

        private static readonly Dictionary<ushort, Rec> _byLevel = new Dictionary<ushort, Rec>();
        private static readonly Dictionary<UT_ChamberLoader, Rec> _byLoader = new Dictionary<UT_ChamberLoader, Rec>();
        private static Func<Vector3, ushort> _innerLocate, _myLocate;
        public static int Registered, Requests, HostLoads;

        internal static void Init()
        {
            Net.On<ChamberLoadRequest>(OnRequest);
        }

        internal static void Reset()
        {
            foreach (var r in new List<Rec>(_byLevel.Values)) Forget(r);
            _byLevel.Clear(); _byLoader.Clear();
        }

        /// <summary>A loader whose chambers are bazaars (only those are networked; other chambers stay vanilla).</summary>
        internal static bool IsNetworked(UT_ChamberLoader l)
        {
            if (l == null || l.chambers == null) return false;
            foreach (var c in l.chambers)
                if (c != null && c.GetComponentInChildren<ENV_RoachTrader>(true) != null) return true;
            return false;
        }

        public static bool IsChamberLevel(ushort level) => _byLevel.ContainsKey(level);

        private static ushort LevelFor(NetId loader)
        {
            uint h = loader.Value * 2654435761u;
            return (ushort)(0xFFC0 | (int)(h >> 26));
        }

        // ------------------------------------------------------------------ vanilla hooks

        /// <summary>LoadChamber prefix. Host (session, bazaar loader): build the live copy at the offset; false = skip vanilla.</summary>
        internal static bool BeforeLoad(UT_ChamberLoader l)
        {
            if (!Net.IsHost || !IsNetworked(l) || l.chambers.Count == 0) return true;
            ref var rng = ref LoaderRng(l);
            var prefab = l.chambers[rng.NextRange(0, l.chambers.Count)];
            var ch = UnityEngine.Object.Instantiate(prefab, l.transform.position + HostOffset, Quaternion.identity, null);
            ch.SetParentLoader(l);
            ch.gameObject.SetActive(false);
            ch.seedSalt = rng.Next();
            WorldLoader.instance?.GetHandholdManager()?.LoadHandholds(ch.gameObject);
            Spawned(l) = ch;
            var rec = Register(l, ch);
            if (rec != null) rec.HostShadow = true;
            ch.gameObject.SetActive(true);     // live: the trader's Start rolls the stock, the barterer scans its counter
            HostLoads++;
            CtLog.Info($"[Chambers] host loaded {ch.name} for {(rec != null ? rec.LoaderId.ToString() : "?")} as level {(rec != null ? rec.Level : 0)} (live, offset)");
            return false;
        }

        /// <summary>LoadChamber postfix (clients): index the fresh chamber and ask the host to load its copy.</summary>
        internal static void AfterLoad(UT_ChamberLoader l)
        {
            if (!Net.IsClient || !IsNetworked(l)) return;
            var ch = Spawned(l);
            if (ch == null) return;
            var rec = Register(l, ch);
            if (rec == null) return;
            Requests++;
            Net.Send(new ChamberLoadRequest { Loader = rec.LoaderId }, Target.Host);
        }

        internal static void AfterEnter(UT_ChamberLoader l)
        {
            if (l != null && _byLoader.TryGetValue(l, out var r)) { r.LocalInside = true; CtLog.Info($"[Chambers] local player entered {r.Chamber?.name} (level {r.Level})"); }
        }

        /// <summary>
        /// LeaveChamber prefix. Not inside (e.g. the host's live copy hears the local player's death): ignore. Host: leave
        /// without destroying (others may be inside). Client: leave but keep the chamber (deactivated).
        /// </summary>
        internal static bool BeforeLeave(UT_ChamberLoader l)
        {
            if (!Net.Active || l == null || !_byLoader.TryGetValue(l, out var r)) return true;
            if (!r.LocalInside) return false;
            r.LocalInside = false;
            if (Net.IsHost)
            {
                AccessTools.Method(typeof(WorldLoader), "ShowWorld")?.Invoke(null, null);
                ENT_Player.playerObject?.Teleport(ExitPos(l), ExitRot(l));
                l.leaveEvent?.Invoke();
                CtLog.Info($"[Chambers] local player left {r.Chamber?.name}; kept live for the others");
                return false;
            }
            l.destroyChamberOnExit = false;      // re-entering finds the same chamber and stock
            return true;
        }

        private static void OnRequest(ChamberLoadRequest m, MessageContext ctx)
        {
            if (!Net.IsHost || ctx.IsLocal) return;
            if (!StaticIds.TryResolve(m.Loader, out var t) || t == null) { CtLog.Warn($"[Chambers] request for unknown loader {m.Loader}"); return; }
            var l = t.GetComponent<UT_ChamberLoader>();
            if (l == null || !IsNetworked(l)) return;
            if (Spawned(l) != null) return;      // already live
            try { l.LoadChamber(); } catch (Exception e) { CtLog.Error("[Chambers] host load", e); }
        }

        // ------------------------------------------------------------------ registration

        private static Rec Register(UT_ChamberLoader l, M_Chamber ch)
        {
            if (!StaticIds.TryGet(l.transform, out var lid) || !lid.IsStatic) { CtLog.Warn($"[Chambers] loader {l.name} has no static id; chamber not networked"); return null; }
            ushort level = LevelFor(lid);
            if (_byLevel.TryGetValue(level, out var other) && other.Chamber != null && other.Loader != l)
            {
                CtLog.Warn($"[Chambers] level id {level} already used by {other.Chamber.name}; {ch.name} not networked");
                return null;
            }
            if (_byLoader.TryGetValue(l, out var old)) Forget(old);
            var rec = new Rec { Loader = l, LoaderId = lid, Chamber = ch, Level = level, Local = LocalBounds(ch.transform) };
            _byLevel[level] = rec; _byLoader[l] = rec;
            LevelSpace.Register(level, ch.transform);
            uint hash = StaticIds.IndexLevel(level, ch.transform);
            WrapLocate();
            Registered++;
            CtLog.Info($"[Chambers] {ch.name} (loader {lid}) is level {level}, hash {hash:X8}, bounds {rec.Local.size}");
            return rec;
        }

        private static void Forget(Rec r)
        {
            StaticIds.Forget(r.Level);
            LevelSpace.Unregister(r.Level);
            _byLevel.Remove(r.Level);
            if (r.Loader != null) _byLoader.Remove(r.Loader);
        }

        private static Bounds LocalBounds(Transform root)
        {
            bool any = false; var b = new Bounds(Vector3.zero, Vector3.zero);
            // from mesh data (renderer world bounds are stale right after Instantiate): chamber-local and the same everywhere
            foreach (var mf in root.GetComponentsInChildren<MeshFilter>(true))
            {
                if (mf == null || mf.sharedMesh == null || mf.GetComponent<MeshRenderer>() == null) continue;
                var mb = mf.sharedMesh.bounds;
                for (int i = 0; i < 8; i++)
                {
                    var c = mb.center + Vector3.Scale(mb.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                    var p = root.InverseTransformPoint(mf.transform.TransformPoint(c));
                    if (p.sqrMagnitude > 250f * 250f) continue;      // stray far-away helper meshes
                    if (!any) { b = new Bounds(p, Vector3.zero); any = true; } else b.Encapsulate(p);
                }
            }
            if (!any) b = new Bounds(Vector3.zero, Vector3.one * 60f);
            b.Expand(4f);
            return b;
        }

        /// <summary>Positions inside an active chamber are chamber-local on the wire (players, drops, avatars).</summary>
        private static void WrapLocate()
        {
            if (_myLocate != null && LevelSpace.Locate == _myLocate) return;
            _innerLocate = LevelSpace.Locate;
            _myLocate = p =>
            {
                foreach (var r in _byLevel.Values)
                {
                    if (r.Chamber == null || !r.Chamber.gameObject.activeInHierarchy) continue;
                    if (r.Local.Contains(r.Chamber.transform.InverseTransformPoint(p))) return r.Level;
                }
                ushort pc = PrivateChambers.Locate(p);      // per-player chambers (Rho artifact rooms)
                if (pc != LevelSpace.NoLevel) return pc;
                return _innerLocate != null ? _innerLocate(p) : LevelSpace.NoLevel;
            };
            LevelSpace.Locate = _myLocate;
        }

        /// <summary>Install the Locate wrapper (also used by PrivateChambers).</summary>
        internal static void EnsureLocate() => WrapLocate();

        internal static void Tick()
        {
            if (_myLocate != null && LevelSpace.Locate != _myLocate) WrapLocate();   // World re-set its delegate
            if (_byLevel.Count == 0) return;
            List<Rec> gone = null;
            foreach (var r in _byLevel.Values) if (r.Chamber == null) (gone ?? (gone = new List<Rec>())).Add(r);
            if (gone != null) foreach (var r in gone) { CtLog.Info($"[Chambers] chamber level {r.Level} destroyed"); Forget(r); }
        }

        public static string Describe()
        {
            var sb = new System.Text.StringBuilder($"chambers={_byLevel.Count} registered={Registered} requests={Requests} hostLoads={HostLoads}");
            foreach (var r in _byLevel.Values)
                sb.Append($" [{r.Level}:{(r.Chamber != null ? r.Chamber.name : "-")}{(r.LocalInside ? " inside" : "")}{(r.HostShadow ? " live" : "")}]");
            return sb.Append(" | ").Append(BazaarSales.Describe()).ToString();
        }

        /// <summary>Dev: the nearest bazaar loader (any distance).</summary>
        internal static UT_ChamberLoader NearestLoader(Vector3 p)
        {
            UT_ChamberLoader best = null; float bd = float.MaxValue;
            foreach (var l in UnityEngine.Object.FindObjectsByType<UT_ChamberLoader>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (!IsNetworked(l)) continue;
                float d = (l.transform.position - p).sqrMagnitude;
                if (d < bd) { bd = d; best = l; }
            }
            return best;
        }

        internal static bool LocalInsideAny()
        {
            foreach (var r in _byLevel.Values) if (r.LocalInside) return true;
            return false;
        }
    }

    public sealed class ChambersModule : CtModule
    {
        public override string Name => "Chambers";
        public override int Order => 32;
        public override void Init() { Chambers.Init(); BazaarSales.Init(); }
        public override void Update() { if (Net.Active) { Chambers.Tick(); BazaarSales.Tick(); } }
        public override void OnSessionEnded(string reason) { Chambers.Reset(); BazaarSales.Reset(); }
        public override void OnSceneLoaded(string sceneName) { Chambers.Reset(); BazaarSales.Reset(); }
        public override void OnPeerJoined(NetPeerInfo peer) => BazaarSales.SendTo(peer.Id);
    }

    [HarmonyPatch(typeof(UT_ChamberLoader), nameof(UT_ChamberLoader.LoadChamber))]
    internal static class Patch_UT_ChamberLoader_LoadChamber
    {
        private static bool Prefix(UT_ChamberLoader __instance) => Chambers.BeforeLoad(__instance);
        private static void Postfix(UT_ChamberLoader __instance) { try { Chambers.AfterLoad(__instance); } catch (Exception e) { CtLog.Error("[Chambers] load", e); } }
    }

    /// <summary>Host → everybody: these sale items were bought (no longer "unpurchased" / "ItemLocked").</summary>
    [NetMessage(MsgIds.InteractBase + 34, HostOnly = true)]
    public struct BazaarSold : INetMessage
    {
        public List<NetId> Ids;
        public void Write(BitWriter w)
        {
            int n = Ids != null ? Math.Min(Ids.Count, 64) : 0;
            w.WriteVarUInt((uint)n);
            for (int i = 0; i < n; i++) Ids[i].Write(w);
        }
        public void Read(BitReader r)
        {
            Ids = new List<NetId>();
            uint n = r.ReadVarUInt();
            if (n > 64) return;
            for (uint i = 0; i < n && !r.Overflow; i++) Ids.Add(NetId.Read(r));
        }
    }

    /// <summary>
    /// Purchases. The host's barterer decides (TryPurchase is host-only); the item a player carried to the counter is a
    /// dropped item owned by that player, so its "unpurchased" state does not flow back through the item replication
    /// (the owner sends it). The host therefore announces what was bought; every machine (and late joiners, from the
    /// host's list) removes "unpurchased"/"ItemLocked" from those items. The items given in exchange are destroyed by
    /// the trader's sweep on the host (normal item removal).
    /// </summary>
    public static class BazaarSales
    {
        private static readonly AccessTools.FieldRef<ENV_Barterer, int> Value = AccessTools.FieldRefAccess<ENV_Barterer, int>("currentValue");
        private static readonly HashSet<NetId> _sold = new HashSet<NetId>();        // host: everything sold this run
        private static readonly HashSet<NetId> _pending = new HashSet<NetId>();     // client: not resolvable yet
        public static int Sales, Applied;

        internal static void Init()
        {
            Net.On<BazaarSold>(OnSold);
        }

        internal static void Reset() { _sold.Clear(); _pending.Clear(); _payments.Clear(); _lastPayments = null; }

        /// <summary>Host: items given in exchange, destroyed if the trader's sweep (an animation event) does not.</summary>
        private static readonly List<(Item_Object io, float at)> _payments = new List<(Item_Object, float)>();
        private static List<Item_Object> _lastPayments;

        internal static List<NetId> BeforePurchase(ENV_Barterer b)
        {
            _lastPayments = null;
            if (!Net.IsHost || b == null) return null;
            var forSale = new List<NetId>();
            var pay = new List<Item_Object>();
            var sb = new System.Text.StringBuilder();
            foreach (var io in b.itemsInZone)
            {
                if (io == null || io.itemData == null) continue;
                bool sale = io.itemData.HasTag("unpurchased");
                sb.Append($"{io.itemData.prefabName}(worth {io.itemData.worth}{(sale ? " for sale" : "")}) ");
                var ni = io.GetComponent<NetItem>();
                if (sale && ni != null && ni.IsRegistered) forSale.Add(ni.Id);
                if (!sale) pay.Add(io);
            }
            _lastPayments = pay;
            CtLog.Info($"[Bazaar] purchase tried on the host: value {Value(b)}, counter: {sb}");
            return forSale;
        }

        internal static void AfterPurchase(List<NetId> forSale)
        {
            if (forSale == null || forSale.Count == 0) return;
            if (_lastPayments != null)
                foreach (var io in _lastPayments) _payments.Add((io, Time.time + 4f));
            _lastPayments = null;
            var sold = new List<NetId>();
            foreach (var id in forSale)
            {
                var ni = Replicator.TryGet(id, out var o) ? o as NetItem : null;
                if (ni != null && ni.ItemObject != null && ni.ItemObject.itemData != null && !ni.ItemObject.itemData.HasTag("unpurchased")) sold.Add(id);
            }
            if (sold.Count == 0) return;
            foreach (var id in sold) _sold.Add(id);
            Sales++;
            CtLog.Info($"[Bazaar] sold {sold.Count} item(s): {string.Join(", ", sold)}");
            Net.Send(new BazaarSold { Ids = sold }, Target.Others);
        }

        /// <summary>Host: a joiner gets the sold list after its join sync.</summary>
        internal static void SendTo(byte peer)
        {
            if (!Net.IsHost || _sold.Count == 0) return;
            Net.Send(new BazaarSold { Ids = new List<NetId>(_sold) }, Target.ToPeer(peer));
        }

        private static void OnSold(BazaarSold m, MessageContext ctx)
        {
            if (!ctx.FromHost || ctx.IsLocal || m.Ids == null) return;
            foreach (var id in m.Ids) _pending.Add(id);
            Tick();
        }

        internal static void Tick()
        {
            // host: the trader's sweep is an animation event, which does not fire while its animator is culled (nobody
            // looks at it on the host): take the payment ourselves
            for (int i = _payments.Count - 1; i >= 0; i--)
            {
                var (io, at) = _payments[i];
                if (io == null || io.itemData == null || io.itemData.inventory != null) { _payments.RemoveAt(i); continue; }
                if (Time.time < at) continue;
                _payments.RemoveAt(i);
                CtLog.Info($"[Bazaar] trader takes the payment {io.itemData.prefabName}");
                try { io.itemData.Destroy(); } catch (Exception e) { CtLog.Warn("[Bazaar] payment: " + e.Message); }
            }
            if (_pending.Count == 0) return;
            List<NetId> done = null;
            foreach (var id in _pending)
            {
                var ni = Replicator.TryGet(id, out var o) ? o as NetItem : null;
                if (ni == null || ni.ItemObject == null || ni.ItemObject.itemData == null) continue;
                var data = ni.ItemObject.itemData;
                data.itemTags?.Remove("unpurchased");
                ni.ItemObject.GetTagger()?.RemoveTag("ItemLocked");
                Applied++;
                (done ?? (done = new List<NetId>())).Add(id);
            }
            if (done != null) foreach (var id in done) _pending.Remove(id);
        }

        public static string Describe() => $"bazaar sales={Sales} sold={_sold.Count} applied={Applied} pending={_pending.Count}";
    }

    [HarmonyPatch(typeof(ENV_Barterer), nameof(ENV_Barterer.TryPurchase))]
    internal static class Patch_ENV_Barterer_TryPurchase_Sales
    {
        private static void Prefix(ENV_Barterer __instance, out List<NetId> __state) => __state = BazaarSales.BeforePurchase(__instance);
        private static void Postfix(List<NetId> __state) { try { BazaarSales.AfterPurchase(__state); } catch (Exception e) { CtLog.Error("[Bazaar] sale", e); } }
    }

    [HarmonyPatch(typeof(UT_ChamberLoader), nameof(UT_ChamberLoader.EnterChamber))]
    internal static class Patch_UT_ChamberLoader_EnterChamber
    {
        private static void Postfix(UT_ChamberLoader __instance) => Chambers.AfterEnter(__instance);
    }

    [HarmonyPatch(typeof(UT_ChamberLoader), nameof(UT_ChamberLoader.LeaveChamber))]
    internal static class Patch_UT_ChamberLoader_LeaveChamber
    {
        private static bool Prefix(UT_ChamberLoader __instance) => Chambers.BeforeLeave(__instance);
    }
}
