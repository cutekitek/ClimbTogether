using System;
using System.Collections.Generic;
using System.Text;
using BepInEx.Configuration;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    /// <summary>
    /// Every player gets their own set of the guaranteed equipment.
    ///
    /// Vanilla places story/guaranteed tools as plain <see cref="Item_Object"/>s inside level prefabs (no spawner):
    /// e.g. <c>Campaign_Interlude_Chute_To_Habitation</c> (flashlight + flare gun + 3 flares, before the Service Shaft),
    /// <c>Campaign_Interlude_Duct_To_Abyss_01</c> (flashlight + flare gun), <c>Campaign_Interlude_Abyss_To_Nest_01_SafeArea</c>
    /// and <c>Campaign_Interlude_Diver_To_Nest_SafeArea_01</c> (handgun + 2×10mm ammo and the trinket pouch
    /// <c>Item_Trinket_Pouch</c>, which is used at once on pickup: one extra bag pouch each, before the Nest), the endless
    /// start levels. Random loot comes from <c>UT_SPT_Spawner</c> tables and <c>UT_SpawnChance</c>-gated placements of
    /// consumables, and stays shared. See docs/STATUS.md and the dev action <c>itemscan</c>.
    ///
    /// The host groups the level's placed items whose prefab is in <c>[Items] PerPlayerItems</c> by (parent, prefab)
    /// into clusters. Once the cluster's level has been active for a moment (so UT_SpawnChance / respawn limits have
    /// decided), it counts the originals that are present and spawns copies from the item prefab until the cluster
    /// holds one per player (up to 4). Items of <c>[Items] PerPlayerCompanions</c> (ammo) that lie next to such an item
    /// (same parent) are copied with each extra kit. Copies are ordinary runtime items: the item adoption announces them
    /// (dynamic NetId, ItemObject spawn kind), so pickups, races, despawns and join sync are the normal world-item paths.
    /// Clients never run this; they only receive the host's copies. When a player joins later, clusters that are not
    /// below every player are topped up to the new player count.
    /// </summary>
    public sealed class PerPlayerItemsModule : CtModule
    {
        public override string Name => "PerPlayerItems";
        public override int Order => 31;

        public override void Init()
        {
            PerPlayerItems.Bind();
            PerPlayerReserve.Init();
            StaticIds.LevelIndexed += PerPlayerItems.OnLevelIndexed;
            StaticIds.LevelForgotten += PerPlayerItems.OnLevelForgotten;
        }

        public override void Update()
        {
            if (Net.IsHost && PerPlayerItems.TickHost()) PerPlayerReserve.TickHost();
        }

        // levels are generated (and indexed) before sceneLoaded fires: only drop clusters of destroyed levels here
        public override void OnSceneLoaded(string sceneName) { PerPlayerItems.Prune(); PerPlayerReserve.Reset(); }
        public override void OnSessionStarted() => PerPlayerReserve.Reset();
        public override void OnSessionEnded(string reason) { PerPlayerItems.Reset(); PerPlayerReserve.Reset(); }
        public override void OnPeerJoined(NetPeerInfo peer)
        {
            if (!Net.IsHost) return;
            PerPlayerItems.RequestTopUp();
            PerPlayerReserve.OnPeerJoined(peer.Id);
        }
        public override void OnPeerLeft(NetPeerInfo peer) { if (Net.IsHost) PerPlayerReserve.OnPeerLeft(peer.Id); }
    }

    public static class PerPlayerItems
    {
        public const string DefaultItems = "Item_Flashlight,Item_Flaregun,Item_Handgun,Item_EntityScanner,Item_Cryogun,Item_Trinket_Pouch";
        /// <summary>Defaults of earlier versions: a config still holding one of them gets the current default (new items).</summary>
        private static readonly string[] OldDefaultItems = { "Item_Flashlight,Item_Flaregun,Item_Handgun,Item_EntityScanner,Item_Cryogun" };
        public const string DefaultCompanions = "Item_10mm_Ammo,Item_Flaregun_Ammo";

        public enum StartRoomMode { Off, EndlessOnly, AllModes }
        public const string DefaultStartLevels = "";

        private static ConfigEntry<bool> _enabled, _reserve;
        private static ConfigEntry<StartRoomMode> _startRooms;
        private static ConfigEntry<string> _itemsCfg, _companionsCfg, _startLevelsCfg, _tablesCfg, _tableSkipCfg;
        public const string DefaultTables = "SPT_Artifacts_Greater";
        public const string DefaultTableSkip = "RetirementFund";
        private static readonly HashSet<string> _tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly List<string> _tableSkip = new List<string>();
        private static readonly HashSet<string> _startLevels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> _items = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> _companions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        internal sealed class Cluster
        {
            public ushort Level;
            public Transform Parent;
            public string Prefab;
            public Cluster Main;                 // companions: the per-player item they belong to
            /// <summary>Start-room kit: every player gets as many as there are originals (not "one each" in total).</summary>
            public bool Kit;
            /// <summary>UT_SpawnEntityByID cluster: the originals are the items the spawner created (host runtime spawns).</summary>
            public Transform Spawner;
            /// <summary>UT_SPT_Spawner cluster (spawn table, e.g. the random greater artifact): originals captured at spawn.</summary>
            public UT_SPT_Spawner Spt;
            public readonly List<Item_Object> Originals = new List<Item_Object>();
            public readonly List<NetId> OriginalIds = new List<NetId>();
            public float ActiveFor;              // seconds the parent has been active on the host
            public int Present;                  // originals that exist (in the world or taken) once settled
            public int Created;                  // copies spawned so far
            public readonly List<GameObject> Copies = new List<GameObject>();
            public readonly List<NetId> CopyIds = new List<NetId>();
            /// <summary>Copies (instance ids) whose first id was captured: a later re-drop id is not kit (CaptureCopyIds).</summary>
            public readonly HashSet<int> CopyCaptured = new HashSet<int>();
            public bool Settled => ActiveFor >= SettleSeconds;
            /// <summary>Items of this cluster each player is entitled to (1, or the companion count of one kit).</summary>
            public int Share => Kit ? Mathf.Max(1, Present) : Main == null ? 1 : Mathf.Max(1, Main.Present > 0 ? Present / Main.Present : Present);
        }

        private const float SettleSeconds = 1.5f;
        private const float TickInterval = 0.5f;
        /// <summary>A cluster is still "ahead" of a player when it is no more than this far below them.</summary>
        private const float AheadMargin = 25f;

        private static readonly List<Cluster> _clusters = new List<Cluster>();
        private static readonly HashSet<int> _copyIds = new HashSet<int>();
        internal static List<Cluster> Clusters => _clusters;
        private static float _nextTick, _lastTick;
        public static int CopiesSpawned;

        internal static void Bind()
        {
            var cfg = Plugin.Instance != null ? Plugin.Instance.Config : null;
            if (cfg != null)
            {
                _enabled = cfg.Bind("Items", "PerPlayerItems_Enabled", true,
                    "Host: the guaranteed equipment placed in levels (flashlight, flare gun, handgun...) gets one copy per player.");
                _reserve = cfg.Bind("Items", "PerPlayerItems_Reserve", true,
                    "Host: a player who already took their per-player item cannot take the copies left for the other players.");
                _itemsCfg = cfg.Bind("Items", "PerPlayerItems", DefaultItems,
                    "Host: item prefab names (comma separated) that every player gets their own copy of when they are placed in a level " +
                    "(Item_Trinket_Pouch: the extra bag pouch in the waiting rooms before the Nest).");
                if (Array.IndexOf(OldDefaultItems, (_itemsCfg.Value ?? "").Replace(" ", "")) >= 0)
                {
                    CtLog.Info($"[PerPlayer] PerPlayerItems was an earlier default, updated to {DefaultItems}");
                    _itemsCfg.Value = DefaultItems;
                }
                _companionsCfg = cfg.Bind("Items", "PerPlayerCompanions", DefaultCompanions,
                    "Host: item prefab names copied along with each extra per-player item when they lie next to it (e.g. its ammo).");
                _startRooms = cfg.Bind("Items", "PerPlayerStartRooms", StartRoomMode.EndlessOnly,
                    "Host: the room a run starts in hands out a starting kit (items placed in it and items its UT_SpawnEntityByID spawners create: pitons, food, a gun in Endless Core). Every player gets the whole kit. EndlessOnly = Endless gamemodes.");
                _startLevelsCfg = cfg.Bind("Items", "PerPlayerStartLevels", DefaultStartLevels,
                    "Host: extra level names (comma separated) treated as start rooms wherever they appear (every item in them is copied per player).");
            }
            if (cfg != null)
            {
                _tablesCfg = cfg.Bind("Items", "PerPlayerSpawnTables", DefaultTables,
                    "Host: UT_SPT_Spawner spawn tables (comma separated) whose item every player gets their own of, e.g. the random greater artifact after the Rotten Duct (Campaign_Interlude_Duct_To_Abyss_01). Each extra player's copy is rolled from the same table.");
                _tableSkipCfg = cfg.Bind("Items", "PerPlayerSpawnerSkip", DefaultTableSkip,
                    "Host: spawner object name fragments excluded from PerPlayerSpawnTables (the Nest Egg perk's free artifact is a perk reward).");
            }
            Parse(_startLevelsCfg != null ? _startLevelsCfg.Value : DefaultStartLevels, _startLevels);
            Parse(_tablesCfg != null ? _tablesCfg.Value : DefaultTables, _tables);
            var skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Parse(_tableSkipCfg != null ? _tableSkipCfg.Value : DefaultTableSkip, skip);
            _tableSkip.Clear(); _tableSkip.AddRange(skip);
            Parse(_itemsCfg != null ? _itemsCfg.Value : DefaultItems, _items);
            Parse(_companionsCfg != null ? _companionsCfg.Value : DefaultCompanions, _companions);
        }

        private static void Parse(string list, HashSet<string> into)
        {
            into.Clear();
            foreach (var s in (list ?? "").Split(',', ';'))
                if (s.Trim().Length > 0) into.Add(s.Trim());
        }

        public static bool Enabled => _enabled == null || _enabled.Value;
        public static bool ReserveEnabled => Enabled && (_reserve == null || _reserve.Value);
        public static bool IsPerPlayer(string prefab) => prefab != null && _items.Contains(prefab);

        public static void Reset() { _clusters.Clear(); _copyIds.Clear(); _lastTick = 0f; }

        internal static void Prune() { _clusters.RemoveAll(c => c.Parent == null); _lastTick = 0f; }

        /// <summary>Host: re-check every cluster on the next tick (a player joined).</summary>
        internal static void RequestTopUp() => _nextTick = 0f;

        // ------------------------------------------------------------------ discovery

        internal static void OnLevelIndexed(ushort level, Transform root)
        {
            if (root == null) return;
            try
            {
                _clusters.RemoveAll(c => c.Level == level);
                bool start = IsStartRoom(root);
                var byKey = new Dictionary<(int, string), Cluster>();
                var all = root.GetComponentsInChildren<Item_Object>(true);
                foreach (var io in all) TryAdd(io, level, byKey, companion: false, kit: start);
                if (!start) foreach (var io in all) TryAdd(io, level, byKey, companion: true, kit: false);
                // items created at runtime by UT_SpawnEntityByID: the whole start kit, or a listed prefab anywhere
                foreach (var sp in root.GetComponentsInChildren<UT_SpawnEntityByID>(true))
                {
                    if (sp == null || string.IsNullOrEmpty(sp.idToSpawn)) continue;
                    GameObject asset = null;
                    try { asset = CL_AssetManager.GetAssetGameObject(sp.idToSpawn, sp.customDatabase); } catch { }
                    var aio = asset != null ? asset.GetComponent<Item_Object>() : null;
                    if (aio == null || asset.GetComponent<AIGameEntity>() != null) continue;
                    if (!start && !_items.Contains(aio.itemData != null ? aio.itemData.prefabName : sp.idToSpawn)) continue;
                    var at = sp.customParent != null ? sp.customParent : sp.transform;
                    var cl = new Cluster { Level = level, Parent = at, Spawner = at, Prefab = sp.idToSpawn, Kit = start };
                    byKey[(sp.GetInstanceID(), "spawner")] = cl;
                    _clusters.Add(cl);
                }
                // spawn-table spawners of a per-player table (random greater artifact): originals captured when they spawn
                foreach (var spt in root.GetComponentsInChildren<UT_SPT_Spawner>(true))
                {
                    if (spt == null || spt.spawnTable == null || !_tables.Contains(spt.spawnTable.name)) continue;
                    bool skip = false;
                    foreach (var f in _tableSkip) if (PathHas(spt.transform, root, f)) { skip = true; break; }
                    if (skip) continue;
                    var cl = new Cluster { Level = level, Parent = spt.transform, Spt = spt, Prefab = spt.spawnTable.name, Kit = false };
                    byKey[(spt.GetInstanceID(), "spt")] = cl;
                    _clusters.Add(cl);
                }
                if (byKey.Count > 0)
                    CtLog.Info($"[PerPlayer] level {level} ({root.name}){(start ? " start room" : "")}: {Describe(byKey.Values)}");
            }
            catch (Exception e) { CtLog.Error("[PerPlayer] level indexed", e); }
        }

        private static void TryAdd(Item_Object io, ushort level, Dictionary<(int, string), Cluster> byKey, bool companion, bool kit)
        {
            var prefab = io != null && io.itemData != null ? io.itemData.prefabName : null;
            if (string.IsNullOrEmpty(prefab) || io.transform.parent == null) return;
            if (!kit && (companion ? !_companions.Contains(prefab) : !_items.Contains(prefab))) return;
            if (io.GetComponentInParent<UT_SpawnEntityByID>(true) != null) return;   // a spawner's product: its own cluster
            if (io.GetComponent<AIGameEntity>() != null) return;
            var parent = io.transform.parent;
            Cluster main = null;
            if (companion)
            {
                // a companion belongs to a per-player item lying under the same parent
                foreach (var c in byKey.Values) if (c.Main == null && c.Parent == parent) { main = c; break; }
                if (main == null) return;
            }
            var key = (parent.GetInstanceID(), prefab);
            if (!byKey.TryGetValue(key, out var cl))
            {
                cl = new Cluster { Level = level, Parent = parent, Prefab = prefab, Main = main, Kit = kit };
                byKey[key] = cl;
                _clusters.Add(cl);
            }
            StaticIds.TryGet(io.transform, out var id);
            cl.Originals.Add(io);
            cl.OriginalIds.Add(id);
        }

        internal static void OnLevelForgotten(ushort level) => _clusters.RemoveAll(c => c.Level == level);

        // ------------------------------------------------------------------ host tick

        /// <summary>Host, every frame; returns true when the (0.5 s) cluster tick ran.</summary>
        internal static bool TickHost()
        {
            if (!Net.Active || !Enabled || _clusters.Count == 0) return false;
            float now = Time.time;
            if (now < _nextTick) return false;
            float dt = _lastTick > 0f ? Mathf.Clamp(now - _lastTick, 0f, 2f) : TickInterval;
            _lastTick = now;
            _nextTick = now + TickInterval;
            int players = Mathf.Clamp(Net.PlayerCount, 1, NetConst.MaxPlayers);
            // main items first, so their companions see this tick's copies
            for (int pass = 0; pass < 2; pass++)
                for (int i = _clusters.Count - 1; i >= 0; i--)
                {
                    var c = _clusters[i];
                    if ((c.Main != null) != (pass == 1)) continue;
                    if (c.Parent == null) { _clusters.RemoveAt(i); continue; }
                    try { TickCluster(c, players, dt); }
                    catch (Exception e) { CtLog.Error("[PerPlayer] cluster " + c.Prefab, e); _clusters.RemoveAt(i); }
                }
            return true;
        }

        private static void TickCluster(Cluster c, int players, float dt)
        {
            if (!c.Parent.gameObject.activeInHierarchy) { if (!c.Settled) c.ActiveFor = 0f; return; }
            c.ActiveFor += dt;
            if (c.Spawner != null) RefreshSpawned(c);
            if (c.Spt != null && c.Originals.Count == 0) FindSptOriginals(c);
            RefreshIds(c);
            if (!c.Settled) return;
            CaptureCopyIds(c);

            int present = 0;
            for (int i = 0; i < c.Originals.Count; i++) if (Exists(c.Originals[i], c.OriginalIds[i])) present++;
            if (present > c.Present) c.Present = present;   // an original enabled later by a level event counts too
            if (c.Present == 0) return;

            int wanted = c.Kit ? c.Present * (players - 1)
                : c.Main == null ? Mathf.Max(0, players - c.Present)
                : (c.Main.Present > 0 ? Mathf.CeilToInt((float)c.Main.Created * c.Present / c.Main.Present) : 0);
            if (c.Created >= wanted) return;
            if (!IsAhead(c)) return;

            var sources = new List<Item_Object>();
            foreach (var o in c.Originals) if (o != null && o.gameObject.activeInHierarchy) sources.Add(o);
            if (sources.Count == 0) foreach (var o in c.Originals) if (o != null) sources.Add(o);
            if (sources.Count == 0) return;

            var placed = new List<Vector3>();
            foreach (var o in sources) placed.Add(o.transform.position);
            foreach (var g in c.Copies) if (g != null) placed.Add(g.transform.position);

            var sb = new StringBuilder();
            while (c.Created < wanted)
            {
                var src = sources[c.Created % sources.Count];
                // the prefab the original actually is (a spawner's item may have been replaced, e.g. handgun -> crossbow)
                string prefab = (c.Spt != null ? RollTablePrefab(c, c.Created) : null)
                    ?? (src.itemData != null && !string.IsNullOrEmpty(src.itemData.prefabName) ? src.itemData.prefabName : c.Prefab);
                var asset = CL_AssetManager.GetItemObjectPrefab(prefab);
                if (asset == null) { CtLog.Warn("[PerPlayer] no item prefab " + prefab); c.Created = wanted; break; }
                var pos = FindSpot(src, c.Created / sources.Count + 1, placed, out bool stacked);
                var go = SpawnCopy(asset, src, pos, c.Level, stacked);
                c.Created++;
                if (go == null) continue;
                c.Copies.Add(go);
                _copyIds.Add(go.GetInstanceID());
                placed.Add(go.transform.position);
                CopiesSpawned++;
                sb.Append(stacked ? "stacked " : "beside ");
                CtLog.Debug($"[PerPlayer] copy of {prefab} at {go.transform.position} next to {src.transform.position} (parent {(go.transform.parent != null ? go.transform.parent.name : "-")})");
            }
            CtLog.Info($"[PerPlayer] level {c.Level}: {(c.Spawner != null ? c.Spawner.name + " -> " : "")}{c.Prefab}{(c.Kit ? " (start kit)" : "")} x{c.Present} + {c.Copies.Count} copies for {players} players ({sb.ToString().Trim()})");
        }

        private static bool PathHas(Transform t, Transform root, string fragment)
        {
            for (var c = t; c != null && c != root; c = c.parent)
                if (c.name.IndexOf(fragment, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        // ---- UT_SPT_Spawner capture (host): which items did this spawn create? ----
        private static Cluster _sptCapture;
        private static readonly HashSet<int> _sptBefore = new HashSet<int>();

        internal static void BeforeSptSpawn(UT_SPT_Spawner s)
        {
            _sptCapture = null;
            if (!Net.IsHost || s == null) return;
            foreach (var c in _clusters) if (c.Spt == s) { _sptCapture = c; break; }
            if (_sptCapture == null) return;
            _sptBefore.Clear();
            foreach (var io in UnityEngine.Object.FindObjectsByType<Item_Object>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                if (io != null) _sptBefore.Add(io.GetInstanceID());
        }

        internal static void AfterSptSpawn(UT_SPT_Spawner s)
        {
            var c = _sptCapture; _sptCapture = null;
            if (c == null || c.Spt != s) return;
            var at = (s.spawnLocation != null ? s.spawnLocation : s.transform).position;
            float r = s.randomOffset + 2f;
            foreach (var io in UnityEngine.Object.FindObjectsByType<Item_Object>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (io == null || _sptBefore.Contains(io.GetInstanceID()) || _copyIds.Contains(io.gameObject.GetInstanceID())) continue;
                if ((io.transform.position - at).sqrMagnitude > r * r || c.Originals.Contains(io)) continue;
                c.Originals.Add(io);
                c.OriginalIds.Add(NetId.None);
                CtLog.Info($"[PerPlayer] {s.name} ({c.Prefab}) spawned {io.itemData?.prefabName}: per player");
            }
            _sptBefore.Clear();
        }

        /// <summary>
        /// The spawner often runs (its Start) before the level is indexed, so the spawn was not seen: adopt the runtime
        /// item of one of the table's prefabs lying at the spawn location instead.
        /// </summary>
        private static void FindSptOriginals(Cluster c)
        {
            var s = c.Spt; var table = s.spawnTable;
            if (table?.spawnList == null) return;
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var a in table.spawnList)
                if (a?.prefabs != null)
                    foreach (var p in a.prefabs)
                    {
                        var pio = p != null ? p.GetComponent<Item_Object>() : null;
                        if (pio?.itemData != null && !string.IsNullOrEmpty(pio.itemData.prefabName)) names.Add(pio.itemData.prefabName);
                    }
            var at = (s.spawnLocation != null ? s.spawnLocation : s.transform).position;
            float r = s.randomOffset + 2f;
            foreach (var io in UnityEngine.Object.FindObjectsByType<Item_Object>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (io?.itemData == null || !names.Contains(io.itemData.prefabName) || io.itemData.inventory != null) continue;
                if (_copyIds.Contains(io.gameObject.GetInstanceID()) || (io.transform.position - at).sqrMagnitude > r * r) continue;
                if (StaticIds.TryGet(io.transform, out var sid) && sid.IsStatic) continue;   // placed in the level, not this spawn
                c.Originals.Add(io);
                c.OriginalIds.Add(NetId.None);
                CtLog.Info($"[PerPlayer] {s.name} ({c.Prefab}) spawned {io.itemData.prefabName} (found at the spawner): per player");
            }
        }

        /// <summary>Prefab of a spawn-table cluster's next copy: rolled from the table (own stream), else the original's.</summary>
        private static string RollTablePrefab(Cluster c, int copyIndex)
        {
            var table = c.Spt != null ? c.Spt.spawnTable : null;
            if (table == null) return null;
            var rng = CL_GameManager.GetSeededRandom(c.Spt.transform);
            rng.inc ^= 0x9E3779B97F4A7C15UL * (ulong)(copyIndex + 1);
            rng.inc |= 1UL;
            for (int tries = 0; tries < 8; tries++)
            {
                var entry = table.GetRandomSpawnObject(ref rng);
                var go = entry?.GetRandomPrefab(ref rng);
                var io = go != null ? go.GetComponent<Item_Object>() : null;
                if (io != null && io.itemData != null && !string.IsNullOrEmpty(io.itemData.prefabName)) return io.itemData.prefabName;
            }
            return null;
        }

        /// <summary>Fill in the ids of originals that registered since (spawners' items announce a frame later).</summary>
        private static void RefreshIds(Cluster c)
        {
            for (int i = 0; i < c.Originals.Count; i++)
            {
                if (!c.OriginalIds[i].IsNone || c.Originals[i] == null) continue;
                var ni = c.Originals[i].GetComponent<NetItem>();
                if (ni != null && ni.IsRegistered) c.OriginalIds[i] = ni.Id;
            }
        }

        /// <summary>Spawner cluster: adopt the items the spawner has created so far as originals (ids once registered).</summary>
        private static void RefreshSpawned(Cluster c)
        {
            foreach (var io in c.Spawner.GetComponentsInChildren<Item_Object>(true))
            {
                if (io == null || _copyIds.Contains(io.gameObject.GetInstanceID())) continue;   // our own copies are never originals
                int i = c.Originals.IndexOf(io);
                var ni = io.GetComponent<NetItem>();
                var id = ni != null && ni.IsRegistered ? ni.Id : NetId.None;
                if (i < 0) { c.Originals.Add(io); c.OriginalIds.Add(id); }
                else if (c.OriginalIds[i].IsNone && !id.IsNone) c.OriginalIds[i] = id;
            }
        }

        /// <summary>
        /// The room the run starts in: the first level of the root branch (Endless gamemodes by default), or a level
        /// named in <c>PerPlayerStartLevels</c>.
        /// </summary>
        private static bool IsStartRoom(Transform root)
        {
            var ml = root.GetComponent<M_Level>();
            if (ml == null) return false;
            string name = root.name.EndsWith("(Clone)") ? root.name.Substring(0, root.name.Length - 7) : root.name;
            if (_startLevels.Contains(name) || (!string.IsNullOrEmpty(ml.levelName) && _startLevels.Contains(ml.levelName))) return true;
            var mode = _startRooms != null ? _startRooms.Value : StartRoomMode.EndlessOnly;
            if (mode == StartRoomMode.Off) return false;
            var gm = CL_GameManager.gamemode;
            if (mode == StartRoomMode.EndlessOnly && (gm == null || !gm.isEndless)) return false;
            var why = new StringBuilder();
            try
            {
                foreach (var b in World.DevWorldAccess.Branches(WorldLoader.instance))
                {
                    if (b == null) continue;
                    var first = b.levelTracker != null && b.levelTracker.Count > 0 ? b.levelTracker[0].GetLevel() : null;
                    why.Append($"branch {b.id} parent={(b.parentLevel != null ? "yes" : "no")} first={(first != null ? first.name : "-")}; ");
                    // the run's first level is indexed before the root branch's tracker lists it (empty tracker)
                    if (b.parentLevel == null) { CtLog.Debug($"[PerPlayer] start room check {root.name}: {why}"); return first == null || first == ml; }
                }
            }
            catch (Exception e) { CtLog.Warn("[PerPlayer] start room check: " + e.Message); }
            CtLog.Debug($"[PerPlayer] start room check {root.name}: gm={gm?.name} endless={gm?.isEndless} {why}");
            return false;
        }

        /// <summary>
        /// The id each copy got when it was announced; captured once per copy. A copy that a player took and later dropped
        /// keeps its GameObject but is re-announced under a NEW id: that is a dropped item now (handed over, thrown away),
        /// no longer kit. Capturing the new id too counted it as kit lying in the world while its taker kept the credit for
        /// the old id, so the reservation refused it to a teammate (0.3.10 play test: "items from the host can't be
        /// picked up"; the client log showed "refused pickup of Item_Flashlight(Clone) NetId(dyn 0:271)").
        /// </summary>
        internal static void CaptureCopyIds(Cluster c)
        {
            foreach (var g in c.Copies)
            {
                if (g == null) continue;
                int iid = g.GetInstanceID();
                if (Items.FixesOn && c.CopyCaptured.Contains(iid)) continue;
                var ni = g.GetComponent<NetItem>();
                if (ni == null || !ni.IsRegistered || !ni.Id.IsDynamic) continue;
                c.CopyCaptured.Add(iid);
                if (!c.CopyIds.Contains(ni.Id)) c.CopyIds.Add(ni.Id);
            }
        }

        private static bool Exists(Item_Object io, NetId id)
        {
            if (!id.IsNone && Items.IsTakenOnHost(id)) return true;
            if (io == null) return !id.IsNone && Items.IsTakenOnHost(id);
            if (io.itemData != null && io.itemData.inventory != null) return true;
            return io.gameObject.activeInHierarchy;
        }

        /// <summary>Some player is not yet past the room: at most <see cref="AheadMargin"/> metres above its items.</summary>
        private static bool IsAhead(Cluster c)
        {
            var all = PlayerRegistry.All;
            if (all.Count == 0) return true;
            float y = c.Parent.position.y;
            for (int i = 0; i < all.Count; i++)
                if (all[i].Position.y <= y + AheadMargin) return true;
            return false;
        }

        private static GameObject SpawnCopy(Item_Object asset, Item_Object src, Vector3 pos, ushort level, bool stacked)
        {
            var parent = InteractScope.LevelParent(level);
            var io = UnityEngine.Object.Instantiate(asset, pos, src.transform.rotation, parent);
            io.transform.localScale = asset.transform.localScale;   // same as the clients' spawn factory
            io.name = asset.name + " (per-player)";
            var srcRb = src.GetComponent<Rigidbody>();
            var rb = io.GetComponent<Rigidbody>();
            // same physics state as the original: a kinematic original may hang on a wall mount or sit high on a
            // ledge (Shaft_Intro's flashlight), where a falling copy would end up far away
            if (srcRb != null && rb != null) rb.isKinematic = srcRb.isKinematic;
            // The item adoption (Item_Object.Start → Items.TickAdoption) announces it next frame as a host runtime item.
            return io.gameObject;
        }

        // ------------------------------------------------------------------ placement

        private static readonly Vector3[] Dirs = new Vector3[8];

        /// <summary>
        /// A free spot on the same surface beside the original (rings of 8 directions, item-sized steps, no walls in
        /// between, no overlap with geometry or other items). Falls back to stacking on top of the original.
        /// </summary>
        internal static Vector3 FindSpot(Item_Object src, int stackIndex, List<Vector3> taken, out bool stacked)
        {
            stacked = false;
            var t = src.transform;
            var b = WorldBounds(src.gameObject);
            float step = Mathf.Clamp(Mathf.Max(b.size.x, b.size.z) + 0.08f, 0.22f, 0.9f);
            Vector3 right = Flat(t.right).normalized, fwd = Flat(t.forward).normalized;
            if (right == Vector3.zero) right = Vector3.right;
            if (fwd == Vector3.zero) fwd = Vector3.Cross(right, Vector3.up).normalized;
            Dirs[0] = right; Dirs[1] = -right; Dirs[2] = fwd; Dirs[3] = -fwd;
            Dirs[4] = (right + fwd).normalized; Dirs[5] = (right - fwd).normalized; Dirs[6] = (-right + fwd).normalized; Dirs[7] = (-right - fwd).normalized;
            // from the item's centre: a ray starting inside the shelf collider (bounds dip into it) would miss it
            bool hasSupport = Support(src.transform, b.center, b.extents.y + 0.6f, out float supportY);
            int nNear = 0, nWall = 0, nFloor = 0, nHeight = 0, nOverlap = 0;
            for (int ring = 1; ring <= 3; ring++)
                foreach (var d in Dirs)
                {
                    var c = b.center + d * step * ring;
                    bool near = false;
                    foreach (var p in taken) if ((Flat(p - (t.position + (c - b.center)))).sqrMagnitude < step * step * 0.6f) { near = true; break; }
                    if (near) { nNear++; continue; }
                    if (Blocked(src.transform, b.center, c)) { nWall++; continue; }
                    float dy = 0f;
                    if (hasSupport)
                    {
                        if (!Support(src.transform, new Vector3(c.x, b.max.y + 0.05f, c.z), b.size.y + 0.35f, out float y2)) { nFloor++; continue; }
                        dy = y2 - supportY;
                        if (Mathf.Abs(dy) > 0.12f) { nHeight++; continue; }   // other height = off the shelf / different surface
                    }
                    var center = c + Vector3.up * (dy + 0.02f);
                    if (Overlaps(src.transform, center, b.extents * 0.85f)) { nOverlap++; continue; }
                    return t.position + (center - b.center);
                }
            stacked = true;
            CtLog.Debug($"[PerPlayer] no free spot beside {src.name} (size {b.size}, step {step:F2}, support {hasSupport}): near {nNear} wall {nWall} noFloor {nFloor} height {nHeight} overlap {nOverlap}");
            return t.position + Vector3.up * ((b.size.y + 0.04f) * stackIndex);
        }

        private static Vector3 Flat(Vector3 v) { v.y = 0f; return v.sqrMagnitude < 1e-8f ? Vector3.zero : v; }

        private static Bounds WorldBounds(GameObject go)
        {
            bool any = false; var b = new Bounds(go.transform.position, Vector3.zero);
            foreach (var col in go.GetComponentsInChildren<Collider>())
            {
                if (col.isTrigger || !col.enabled) continue;
                if (!any) { b = col.bounds; any = true; } else b.Encapsulate(col.bounds);
            }
            if (!any)
                foreach (var r in go.GetComponentsInChildren<Renderer>())
                {
                    if (!any) { b = r.bounds; any = true; } else b.Encapsulate(r.bounds);
                }
            if (!any) b = new Bounds(go.transform.position, Vector3.one * 0.3f);
            return b;
        }

        /// <summary>Colliders that do not count as world geometry: the item itself, players and their proxies.</summary>
        private static bool Ignored(Collider col, Transform self)
        {
            if (col == null || col.isTrigger) return true;
            if (col.transform.IsChildOf(self)) return true;
            if (col.GetComponentInParent<ENT_Player>() != null) return true;
            if (col.GetComponentInParent<Players.RemotePlayerProxy>() != null) return true;
            return false;
        }

        private static bool Support(Transform self, Vector3 from, float dist, out float y)
        {
            y = 0f; float best = float.MaxValue; bool found = false;
            foreach (var h in Physics.RaycastAll(from, Vector3.down, dist, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
            {
                if (Ignored(h.collider, self) || h.collider.GetComponentInParent<Item_Object>() != null) continue;
                if (h.distance < best) { best = h.distance; y = h.point.y; found = true; }
            }
            return found;
        }

        private static bool Blocked(Transform self, Vector3 a, Vector3 b)
        {
            var d = b - a; float len = d.magnitude;
            if (len < 1e-3f) return false;
            foreach (var h in Physics.RaycastAll(a, d / len, len, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                if (!Ignored(h.collider, self) && h.collider.GetComponentInParent<Item_Object>() == null) return true;
            return false;
        }

        private static bool Overlaps(Transform self, Vector3 center, Vector3 half)
        {
            foreach (var col in Physics.OverlapBox(center, half, Quaternion.identity, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                if (!Ignored(col, self)) return true;
            return false;
        }

        // ------------------------------------------------------------------ debug

        private static string Describe(IEnumerable<Cluster> cs)
        {
            var sb = new StringBuilder();
            foreach (var c in cs) sb.Append(c.Spawner != null ? "spawner " + c.Spawner.name + " -> " : "").Append(c.Prefab).Append('x').Append(c.Originals.Count).Append(c.Main != null ? "(companion of " + c.Main.Prefab + ")" : "").Append(' ');
            return sb.ToString().Trim();
        }

        /// <summary>Dev action <c>ppitems</c>: host clusters and the listed items around the local player.</summary>
        public static string Report(Vector3 around, float radius)
        {
            var sb = new StringBuilder();
            if (Net.IsHost)
            {
                sb.Append($"clusters={_clusters.Count} copies={CopiesSpawned} players={Net.PlayerCount} denials={PerPlayerReserve.Denials}: ");
                foreach (var c in _clusters)
                    sb.Append($"L{c.Level}:{c.Prefab} orig={c.Originals.Count}[{string.Join(",", c.OriginalIds)}] present={c.Present} copies={c.Created}[{string.Join(",", c.CopyIds)}]{(c.Settled ? "" : " (unsettled)")}; ");
            }
            var counts = new SortedDictionary<string, (int stat, int dyn, int taken)>();
            var detail = new StringBuilder();
            foreach (var io in UnityEngine.Object.FindObjectsByType<Item_Object>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                var p = io != null && io.itemData != null ? io.itemData.prefabName : null;
                if (p == null) continue;
                if ((io.transform.position - around).sqrMagnitude > radius * radius || io.itemData.inventory != null) continue;
                var ni = io.GetComponent<NetItem>();
                if (detail.Length < 1500)
                    detail.Append($"{p}@{(ni != null && ni.IsRegistered ? ni.Id.ToString() : "unreg")}({io.transform.position.x:F1},{io.transform.position.y:F1},{io.transform.position.z:F1}) L{LevelSpace.LevelOf(io.transform)} parent={(io.transform.parent != null ? io.transform.parent.name : "-")}; ");
                counts.TryGetValue(p, out var v);
                if (ni != null && ni.IsRegistered && ni.Id.IsDynamic) v.dyn++; else v.stat++;
                counts[p] = v;
            }
            sb.Append($"| reserved-for-others here={PerPlayerReserve.BlockedLocalCount} refusals={PerPlayerReserve.LocalRefusals} | within {radius:F0} m: ");
            foreach (var kv in counts) sb.Append($"{kv.Key} placed={kv.Value.stat} copies={kv.Value.dyn}; ");
            return sb.Append("| ").Append(detail).ToString();
        }
    }

    /// <summary>UT_SPT_Spawner.Spawn(string): note which items a per-player spawn-table spawner created (host).</summary>
    [HarmonyLib.HarmonyPatch(typeof(UT_SPT_Spawner), nameof(UT_SPT_Spawner.Spawn), new[] { typeof(string) })]
    internal static class Patch_UT_SPT_Spawner_Spawn_PerPlayer
    {
        private static void Prefix(UT_SPT_Spawner __instance) { try { PerPlayerItems.BeforeSptSpawn(__instance); } catch (Exception e) { CtLog.Error("[PerPlayer] spt", e); } }
        private static void Postfix(UT_SPT_Spawner __instance) { try { PerPlayerItems.AfterSptSpawn(__instance); } catch (Exception e) { CtLog.Error("[PerPlayer] spt", e); } }
    }
}
