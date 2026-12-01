using System;
using System.Collections;
using System.Collections.Generic;
using ClimbTogether.Networking;
using UnityEngine;
using BranchInfo = WorldLoader.BranchInfo;
using LevelInfo = WorldLoader.LevelInfo;
using GenerationParameters = WorldLoader.GenerationParameters;

namespace ClimbTogether.Game.World
{
    /// <summary>Per level-instance bookkeeping (every machine).</summary>
    internal sealed class LevelRec
    {
        public M_Level Level;
        /// <summary>Game level instance id (WorldLoader idCounter value; host-assigned on clients).</summary>
        public int GameId = -1;
        public ushort NetLevel => LevelChain.ToNetLevel(GameId);
        public bool FlipCalled, Flipped;
        public bool Initialized, Indexed, Published;
        public uint Hash;
        /// <summary>Client: the host entry this level was built from.</summary>
        public ChainEntry Forced;
        /// <summary>Client: non-null while the forced generation that built this level is still running.</summary>
        public ForcedGen Gen;
        public bool FlipApplied;
        public bool ApplyAnchor;
        public Vector3 AnchorPos;
        public Quaternion AnchorRot;
    }

    /// <summary>A client generation driven by a host chunk.</summary>
    internal sealed class ForcedGen
    {
        public BranchInfo Branch;
        public ChainChunk Chunk;
        public Queue<ChainEntry> Queue;
        public readonly HashSet<BranchInfo.LevelId> Fixed = new HashSet<BranchInfo.LevelId>();
        public readonly List<LevelRec> Recs = new List<LevelRec>();
        /// <summary>This generation creates the first level of an empty, parentless branch (anchor applies).</summary>
        public bool First;
    }

    /// <summary>
    /// Host-authoritative level chain.
    /// <list type="bullet">
    /// <item>Host: every generated level is recorded (id, asset, region, flip, levelSeed, safe-area id) and, once its
    /// batch finished (M_Level.Initialize ran and WorldLoader is idle), published to following clients.</item>
    /// <item>Client: never rolls its own level list. Every GenerateLevels call is replaced by a "replace" generation fed
    /// with host entries; OnSpawn forces the host's id/region, Initialize forces the levelSeed, SetFlipped forces the flip.</item>
    /// <item>Every machine: when a level's hierarchy is final (HandholdManager.LoadHandholds postfix, before the level is
    /// first activated so no Start() ran yet) it is registered in LevelSpace and indexed in StaticIds.</item>
    /// </list>
    /// </summary>
    internal static class LevelChain
    {
        private static readonly Dictionary<M_Level, LevelRec> _recs = new Dictionary<M_Level, LevelRec>();
        private static readonly Dictionary<ushort, LevelRec> _byNet = new Dictionary<ushort, LevelRec>();
        private static readonly List<ForcedGen> _activeGens = new List<ForcedGen>();
        private static readonly HashSet<GenerationParameters> _passThrough = new HashSet<GenerationParameters>();

        /// <summary>Client: chunks received from the host, not yet generated.</summary>
        public static readonly List<(ChainChunk chunk, float time)> Pending = new List<(ChainChunk, float)>();
        public static bool InitialGenDone;
        /// <summary>Client: a RunStart arrived and the old world is still loaded; its chunks wait for the new WorldLoader.</summary>
        public static bool HoldForNewWorld;
        public static int GenRunning;
        /// <summary>Host: RestartGenerationFromLevelList ran; the next published root chunk resets clients.</summary>
        public static bool HostResetPending;
        /// <summary>Client: (level, hash) pairs to report to the host.</summary>
        public static readonly List<(ushort id, uint hash)> PendingHashes = new List<(ushort, uint)>();
        public static int Mismatches;

        public static IReadOnlyDictionary<ushort, LevelRec> Indexed => _byNet;
        public static int RecCount => _recs.Count;

        public static ushort ToNetLevel(int gameId) => gameId < 0 ? LevelSpace.NoLevel : (ushort)((gameId + 1) & 0xFFFF);

        public static LevelRec Rec(M_Level l) => l != null && _recs.TryGetValue(l, out var r) ? r : null;

        // =============================================================== registry / lookup

        public static IEnumerable<LevelInfo> AllLevelInfos(WorldLoader wl)
        {
            foreach (var b in GameAccess.Branches(wl))
                if (b.levelTracker != null)
                    foreach (var li in b.levelTracker)
                        if (li != null) yield return li;
        }

        public static LevelInfo FindLevelInfo(WorldLoader wl, M_Level lvl)
        {
            if (lvl == null) return null;
            foreach (var li in AllLevelInfos(wl)) if (li.GetLevel() == lvl) return li;
            return null;
        }

        public static LevelInfo FindByGameId(WorldLoader wl, int id)
        {
            foreach (var li in AllLevelInfos(wl)) if (GameAccess.GameId(li) == id) return li;
            return null;
        }

        public static ushort NetLevelOf(LevelInfo li) => li == null ? LevelSpace.NoLevel : ToNetLevel(GameAccess.GameId(li));

        public static bool TryGetLevel(ushort id, out M_Level lvl)
        {
            lvl = null;
            if (!_byNet.TryGetValue(id, out var r) || r.Level == null) return false;
            lvl = r.Level; return true;
        }

        private static ushort _lastLocate;

        /// <summary>LevelSpace.Locate: the registered level whose bounds contain the point, else the nearest one.</summary>
        public static ushort Locate(Vector3 world)
        {
            if (_byNet.Count == 0) return LevelSpace.NoLevel;
            if (_lastLocate != 0 && _byNet.TryGetValue(_lastLocate, out var cached) && cached.Level != null && Contains(cached.Level, world, out _))
                return _lastLocate;
            ushort best = LevelSpace.NoLevel; float bestD = float.PositiveInfinity;
            foreach (var kv in _byNet)
            {
                var l = kv.Value.Level;
                if (l == null) continue;
                if (Contains(l, world, out float d)) { _lastLocate = kv.Key; return kv.Key; }
                if (d < bestD) { bestD = d; best = kv.Key; }
            }
            return best;
        }

        private static bool Contains(M_Level l, Vector3 world, out float sqrDist)
        {
            var p = l.transform.worldToLocalMatrix.MultiplyPoint3x4(world);
            var b = l.GetLocalBounds();
            if (b.Contains(p)) { sqrDist = 0f; return true; }
            sqrDist = b.SqrDistance(p);
            return false;
        }

        // =============================================================== indexing

        private static void Index(LevelRec rec)
        {
            if (rec.Indexed || rec.Level == null || !Net.Active) return;
            ushort id = rec.NetLevel;
            if (id == LevelSpace.NoLevel) { CtLog.Warn("[World] level without id: " + rec.Level.name); return; }
            if (_byNet.TryGetValue(id, out var old) && old != rec)
            {
                CtLog.Error($"[World] duplicate level id {id}: {(old.Level != null ? old.Level.name : "destroyed")} vs {rec.Level.name}; replacing");
                Forget(old);
            }
            _byNet[id] = rec;
            LevelSpace.Register(id, rec.Level.transform);
            rec.Hash = StaticIds.IndexLevel(id, rec.Level.transform);
            rec.Indexed = true;
            if (Net.IsClient) PendingHashes.Add((id, rec.Hash));
            CtLog.Debug($"[World] indexed level {id} {rec.Level.name} hash {rec.Hash:X8}");
        }

        private static void Forget(LevelRec rec)
        {
            if (!rec.Indexed) return;
            ushort id = rec.NetLevel;
            StaticIds.Forget(id);
            LevelSpace.Unregister(id);
            if (_byNet.TryGetValue(id, out var cur) && cur == rec) _byNet.Remove(id);
            if (_lastLocate == id) _lastLocate = 0;
            rec.Indexed = false;
        }

        /// <summary>Session started mid-run (host): index the levels that already exist.</summary>
        public static void IndexExisting()
        {
            var wl = WorldLoader.instance;
            if (wl == null) return;
            foreach (var li in AllLevelInfos(wl))
            {
                var lvl = li.GetLevel();
                if (lvl == null) continue;
                if (!_recs.TryGetValue(lvl, out var rec))
                {
                    rec = new LevelRec { Level = lvl, GameId = GameAccess.GameId(li), Initialized = true, FlipCalled = GameAccess.ML_flipped != null && GameAccess.ML_flipped(lvl) };
                    rec.Flipped = rec.FlipCalled;
                    _recs[lvl] = rec;
                }
                Index(rec);
            }
        }

        /// <summary>Session ended: drop all ids (records stay for a later session).</summary>
        public static void ForgetAllIndices()
        {
            foreach (var rec in new List<LevelRec>(_byNet.Values)) Forget(rec);
            _byNet.Clear();
            foreach (var rec in _recs.Values) { rec.Indexed = false; rec.Published = false; }
            PendingHashes.Clear();
        }

        /// <summary>The WorldLoader is gone (scene change): reset everything.</summary>
        public static void ClearAll()
        {
            foreach (var rec in new List<LevelRec>(_byNet.Values)) Forget(rec);
            _byNet.Clear();
            _recs.Clear();
            _activeGens.Clear();
            _passThrough.Clear();
            GenRunning = 0;
            InitialGenDone = false;
            HoldForNewWorld = false;
            HostResetPending = false;
            PendingHashes.Clear();
            Mismatches = 0;
            _lastLocate = 0;
        }

        // =============================================================== patch handlers

        /// <summary>WorldLoader.GenerateLevels prefix. Clients replace every generation with a host-driven one.</summary>
        public static bool GenerateLevelsPrefix(WorldLoader wl, BranchInfo branch, ref GenerationParameters genParams, ref IEnumerator result)
        {
            if (Net.IsHost) { BranchSync.HostResolveGenerator(wl, branch, ref genParams); return true; }
            if (!Net.IsClient) return true;
            if (genParams != null && _passThrough.Contains(genParams)) return true;
            if (!RunLifecycle.ClientFollowing)
            {
                CtLog.Warn("[World] client generation outside a host run: vanilla generation (world will not match the host)");
                return true;
            }
            result = ClientWaitAndGenerate(wl, branch, genParams);
            return false;
        }

        private static IEnumerator ClientWaitAndGenerate(WorldLoader wl, BranchInfo branch, GenerationParameters original)
        {
            WorldLoader.isLoaded = false;
            bool isRoot = branch == null || branch.parentLevel == null;
            ushort parentKey = isRoot ? LevelSpace.NoLevel : NetLevelOf(branch.parentLevel);
            float t0 = Time.realtimeSinceStartup;
            ChainChunk chunk;
            while ((chunk = TakeChunkFor(isRoot, parentKey, !InitialGenDone)) == null)
            {
                float waited = Time.realtimeSinceStartup - t0;
                if (!RunLifecycle.ClientFollowing || waited > (isRoot ? 90f : 60f))
                {
                    if (isRoot)
                    {
                        CtLog.Error($"[World] no level chain from the host after {waited:F0}s; leaving the run");
                        WorldLoader.isLoaded = true;
                        RunLifecycle.ClientAbortToMenu("no world from host");
                        yield break;
                    }
                    // Never generate locally: the levels would not match the host and a branch generated from a
                    // stale current branch throws (GetLevelIdsAfterRegion). Drop the empty branch instead.
                    CtLog.Error($"[World] no host chunk for branch {branch?.id} (parent level {parentKey}) after {waited:F0}s; dropping the branch here");
                    try
                    {
                        var list = GameAccess.WL_branches?.Invoke(wl);
                        if (branch != null && branch.levelTracker != null && branch.levelTracker.Count == 0)
                        {
                            list?.Remove(branch);
                            branch.parent?.children?.Remove(branch);
                            if (wl.currentBranch == branch && list != null && list.Count > 0) wl.currentBranch = branch.parent ?? list[0];
                        }
                    }
                    catch (Exception e) { CtLog.Error("[World] dropping branch", e); }
                    WorldLoader.isLoaded = true;
                    yield break;
                }
                yield return null;
            }
            yield return ForcedGenerate(wl, branch, chunk);
            if (isRoot && !InitialGenDone)
            {
                InitialGenDone = true;
                RunLifecycle.OnClientWorldBuilt();
            }
        }

        /// <summary>Takes the next pending chunk for a branch. For the initial root build, consecutive root chunks are merged.</summary>
        private static ChainChunk TakeChunkFor(bool isRoot, ushort parentKey, bool mergeRoot)
        {
            if (HoldForNewWorld) return null;
            for (int i = 0; i < Pending.Count; i++)
            {
                var c = Pending[i].chunk;
                // A branch's first batch has no previous level; later batches of that branch are continuations.
                if (isRoot ? c.ParentLevel != LevelSpace.NoLevel : (c.ParentLevel != parentKey || c.PrevId >= 0)) continue;
                Pending.RemoveAt(i);
                if (!isRoot || !mergeRoot) return c;
                var merged = new ChainChunk { PrevId = c.PrevId, ParentLevel = c.ParentLevel, HasAnchor = c.HasAnchor, AnchorPos = c.AnchorPos, AnchorRot = c.AnchorRot };
                merged.Entries.AddRange(c.Entries);
                while (i < Pending.Count)
                {
                    var n = Pending[i].chunk;
                    if (n.ParentLevel != LevelSpace.NoLevel || n.Reset || merged.Entries.Count == 0 || n.PrevId != merged.Entries[merged.Entries.Count - 1].Id) break;
                    merged.Entries.AddRange(n.Entries);
                    Pending.RemoveAt(i);
                }
                return merged;
            }
            return null;
        }

        /// <summary>Client: drives continuation chunks (called every frame by the module).</summary>
        public static void ClientDriveChunks()
        {
            if (!Net.IsClient || !InitialGenDone || HoldForNewWorld || GenRunning > 0 || Pending.Count == 0) return;
            var wl = WorldLoader.instance;
            if (wl == null || !WorldLoader.isLoaded || GameAccess.WorldLoaderLoading(wl)) return;

            // Drop branch chunks nobody claimed for a long time (branch never generated on this client).
            for (int i = Pending.Count - 1; i >= 0; i--)
                if (Pending[i].chunk.ParentLevel != LevelSpace.NoLevel && Time.realtimeSinceStartup - Pending[i].time > 120f)
                {
                    CtLog.Warn($"[World] dropping unclaimed branch chunk (parent level {Pending[i].chunk.ParentLevel}, {Pending[i].chunk.Entries.Count} levels)");
                    Pending.RemoveAt(i);
                }

            // Root chunks, and continuation chunks of side branches whose previous level exists here.
            int idx = Pending.FindIndex(p => p.chunk.ParentLevel == LevelSpace.NoLevel
                                             || (p.chunk.PrevId >= 0 && FindByGameId(wl, p.chunk.PrevId) != null));
            if (idx < 0) return;
            var chunk = Pending[idx].chunk;
            Pending.RemoveAt(idx);

            BranchInfo branch;
            if (chunk.Reset)
            {
                CtLog.Info("[World] host regenerated its world: rebuilding");
                try { GameAccess.WL_UnloadAllLevels?.Invoke(wl, null); } catch (Exception e) { CtLog.Error("[World] UnloadAllLevels", e); }
                branch = wl.currentBranch;
            }
            else
            {
                var prev = chunk.PrevId >= 0 ? FindByGameId(wl, chunk.PrevId) : null;
                branch = prev?.branch ?? wl.currentBranch;
                if (prev == null && chunk.PrevId >= 0)
                    CtLog.Error($"[World] chunk chains onto level #{chunk.PrevId} which this client does not have; appending to the current branch");
                else if (branch?.levelTracker != null && branch.levelTracker.Count > 0 && branch.levelTracker[branch.levelTracker.Count - 1] != prev)
                    CtLog.Warn($"[World] chunk prev #{chunk.PrevId} is not the last level of branch {branch.id}; geometry may diverge");
                try { wl.UnloadPreviousLevels(5); } catch (Exception e) { CtLog.Error("[World] UnloadPreviousLevels", e); }
            }
            if (branch == null) { CtLog.Error("[World] no branch to generate into"); return; }
            wl.StartCoroutine(ForcedGenerate(wl, branch, chunk));
        }

        private static IEnumerator ForcedGenerate(WorldLoader wl, BranchInfo branch, ChainChunk chunk)
        {
            var holders = new List<M_Level.LevelAssetHolder>();
            var entries = new List<ChainEntry>();
            foreach (var e in chunk.Entries)
            {
                var h = CL_AssetManager.GetLevelAsset(e.Level);
                if (h == null) { CtLog.Error($"[World] level asset '{e.Level}' missing on this machine (content mismatch); skipping #{e.Id}"); continue; }
                // Same as the vanilla paused-levels path. OnSpawn overrides region/subregion again per entry, so a
                // shared holder appearing twice cannot leak the wrong region.
                if (!string.IsNullOrEmpty(e.Region)) h.region = CL_AssetManager.GetRegionAsset(e.Region);
                if (!string.IsNullOrEmpty(e.SubRegion)) h.subregion = CL_AssetManager.GetSubregionAsset(e.SubRegion);
                holders.Add(h); entries.Add(e);
            }
            if (holders.Count == 0) { CtLog.Warn("[World] empty chunk"); yield break; }

            var gen = new ForcedGen
            {
                Branch = branch, Chunk = chunk, Queue = new Queue<ChainEntry>(entries),
                First = branch.levelTracker != null && branch.levelTracker.Count == 0 && branch.parentLevel == null,
            };
            var p = new GenerationParameters { generationType = GenerationParameters.GenerationType.replace, preloadLevels = holders };
            _passThrough.Add(p);
            _activeGens.Add(gen);
            GenRunning++;
            CtLog.Info($"[World] building {entries.Count} host levels (#{entries[0].Id}..#{entries[entries.Count - 1].Id}) into branch {branch.id}");
            IEnumerator inner = null;
            try { inner = GameAccess.GenerateLevels(wl, branch, p); }
            catch (Exception e) { CtLog.Error("[World] GenerateLevels invoke", e); }
            try
            {
                if (inner != null) yield return inner;
            }
            finally
            {
                FinishGen(wl, gen);
                _activeGens.Remove(gen);
                _passThrough.Remove(p);
                GenRunning = Math.Max(0, GenRunning - 1);
            }
        }

        private static void FinishGen(WorldLoader wl, ForcedGen gen)
        {
            foreach (var rec in gen.Recs)
            {
                rec.Gen = null;
                if (rec.Level == null || rec.Forced == null) continue;
                if (GameAccess.ML_isPausingGeneration != null) GameAccess.ML_isPausingGeneration(rec.Level) = rec.Forced.Pausing;
                var li = FindLevelInfo(wl, rec.Level);
                if (li != null) li.stopLevel = rec.Forced.StopLevel;
                if (!rec.Indexed) Index(rec); // LoadHandholds postfix missed (should not happen)
            }
            if (gen.Queue.Count > 0)
                CtLog.Error($"[World] {gen.Queue.Count} host levels were not instantiated (first missing #{gen.Queue.Peek().Id})");
        }

        /// <summary>M_Level.OnSpawn prefix: create the record; on clients bind it to the next host entry.</summary>
        public static void OnSpawnPrefix(M_Level lvl, ref M_Region r, ref M_Subregion s)
        {
            if (lvl == null) return;
            var wl = WorldLoader.instance;
            var rec = new LevelRec { Level = lvl };
            _recs[lvl] = rec;

            ForcedGen gen = null;
            BranchInfo.LevelId levelId = null;
            for (int i = 0; i < _activeGens.Count && gen == null; i++)
            {
                var g = _activeGens[i];
                if (g.Queue.Count == 0 || GameAccess.BI_levelIDs == null) continue;
                var ids = GameAccess.BI_levelIDs(g.Branch);
                var last = ids != null && ids.Count > 0 ? ids[ids.Count - 1] : null;
                if (last != null && !g.Fixed.Contains(last)) { gen = g; levelId = last; }
            }

            if (gen == null)
            {
                // Host / single player: the LevelId was created by idCounter++ right before Instantiate.
                rec.GameId = wl != null && GameAccess.WL_idCounter != null ? GameAccess.WL_idCounter(wl) - 1 : -1;
                return;
            }

            var e = gen.Queue.Dequeue();
            gen.Fixed.Add(levelId);
            gen.Recs.Add(rec);
            rec.Forced = e; rec.Gen = gen; rec.GameId = e.Id;
            levelId.id = e.Id; levelId.level = e.Level; levelId.region = e.Region ?? ""; levelId.subRegion = e.SubRegion ?? "";
            if (wl != null && GameAccess.WL_idCounter != null) GameAccess.WL_idCounter(wl) = e.Id + 1;
            if (!string.IsNullOrEmpty(e.Region)) { var ra = CL_AssetManager.GetRegionAsset(e.Region); if (ra != null) r = ra; }
            if (!string.IsNullOrEmpty(e.SubRegion)) { var sa = CL_AssetManager.GetSubregionAsset(e.SubRegion); if (sa != null) s = sa; }
            if (gen.First && gen.Recs.Count == 1 && gen.Chunk.HasAnchor)
            {
                rec.ApplyAnchor = true;
                rec.AnchorPos = gen.Chunk.AnchorPos;
                rec.AnchorRot = gen.Chunk.AnchorRot;
            }
        }

        /// <summary>M_Level.OnSpawn postfix (clients): mirror safe-area id and apply the host flip exactly once.</summary>
        public static void OnSpawnPostfix(M_Level lvl)
        {
            var rec = Rec(lvl);
            if (rec?.Forced == null) return;
            var e = rec.Forced;
            if (GameAccess.ML_safeAreaID != null) GameAccess.ML_safeAreaID(lvl) = e.SafeAreaId;
            if (GameAccess.SafeAreaCount < e.SafeAreaId) GameAccess.SafeAreaCount = e.SafeAreaId;
            if (e.FlipCalled)
            {
                lvl.transform.localScale = e.Flipped ? new Vector3(-1f, 1f, 1f) : Vector3.one;
                lvl.SetFlipped(e.Flipped);
            }
            rec.FlipApplied = true;
        }

        /// <summary>M_Level.SetFlipped prefix: on host-driven levels, the vanilla rng flip roll is ignored.</summary>
        public static bool SetFlippedPrefix(M_Level lvl)
        {
            var rec = Rec(lvl);
            if (rec?.Forced == null || !rec.FlipApplied) return true;
            lvl.transform.localScale = rec.Forced.FlipCalled && rec.Forced.Flipped ? new Vector3(-1f, 1f, 1f) : Vector3.one;
            return false;
        }

        public static void SetFlippedPostfix(M_Level lvl, bool b)
        {
            var rec = Rec(lvl);
            if (rec == null) return;
            rec.FlipCalled = true;
            rec.Flipped = b;
        }

        /// <summary>HandholdManager.LoadHandholds postfix: the level hierarchy is final. Anchor (joiners) and index.</summary>
        public static void LevelHierarchyReady(GameObject g)
        {
            if (g == null) return;
            var lvl = g.GetComponent<M_Level>();
            var rec = Rec(lvl);
            if (rec == null) return;
            if (rec.ApplyAnchor)
            {
                rec.ApplyAnchor = false;
                float off = GameAccess.WorldOffset(CL_GameManager.gMan);
                lvl.transform.SetPositionAndRotation(rec.AnchorPos + Vector3.up * off, rec.AnchorRot);
                CtLog.Info($"[World] anchored first level #{rec.GameId} at host pose {rec.AnchorPos}");
            }
            Index(rec);
        }

        public static void InitializePrefix(M_Level lvl, ref int seed)
        {
            var rec = Rec(lvl);
            if (rec?.Forced != null) seed = rec.Forced.LevelSeed;
        }

        public static void InitializePostfix(M_Level lvl)
        {
            var rec = Rec(lvl);
            if (rec != null) rec.Initialized = true;
        }

        /// <summary>True while a host-driven generation builds this level (pause/last-level checks are disabled).</summary>
        public static bool InForcedGen(M_Level lvl) => _activeGens.Count > 0 && Rec(lvl)?.Gen != null;

        public static void OnLevelDestroyed(LevelInfo li)
        {
            var lvl = li?.GetLevel();
            if (lvl == null || !_recs.TryGetValue(lvl, out var rec)) return;
            Forget(rec);
            _recs.Remove(lvl);
        }

        // =============================================================== host publishing

        public static ChainEntry BuildEntry(LevelInfo li, LevelRec rec)
        {
            var lvl = li.GetLevel();
            var id = GameAccess.LI_levelID?.Invoke(li);
            return new ChainEntry
            {
                Id = id != null ? id.id : rec.GameId,
                Level = id?.level ?? "",
                Region = id?.region ?? "",
                SubRegion = id?.subRegion ?? "",
                Flipped = GameAccess.ML_flipped != null ? GameAccess.ML_flipped(lvl) : rec.Flipped,
                FlipCalled = rec.FlipCalled,
                StopLevel = li.stopLevel,
                Pausing = GameAccess.ML_isPausingGeneration != null && GameAccess.ML_isPausingGeneration(lvl),
                LevelSeed = GameAccess.ML_levelSeed != null ? GameAccess.ML_levelSeed(lvl) : 0,
                SafeAreaId = GameAccess.ML_safeAreaID != null ? GameAccess.ML_safeAreaID(lvl) : 0,
            };
        }

        /// <summary>Host: publish finished, unpublished levels. Returns the chunks (caller sends them).</summary>
        public static List<ChainChunk> HostCollect(WorldLoader wl)
        {
            List<ChainChunk> result = null;
            if (wl == null || GameAccess.WorldLoaderLoading(wl)) return null;
            foreach (var b in GameAccess.Branches(wl))
            {
                var t = b.levelTracker;
                if (t == null) continue;
                ChainChunk cur = null;
                for (int i = 0; i < t.Count; i++)
                {
                    var li = t[i];
                    var lvl = li?.GetLevel();
                    var rec = Rec(lvl);
                    if (rec == null || rec.Published || !rec.Initialized) { cur = null; continue; }
                    if (cur == null)
                    {
                        cur = new ChainChunk
                        {
                            PrevId = i > 0 ? GameAccess.GameId(t[i - 1]) : -1,
                            ParentLevel = b.parentLevel != null ? NetLevelOf(b.parentLevel) : LevelSpace.NoLevel,
                        };
                        if (HostResetPending && b == wl.currentBranch && i == 0) { cur.Reset = true; HostResetPending = false; }
                        (result ?? (result = new List<ChainChunk>())).Add(cur);
                    }
                    cur.Entries.Add(BuildEntry(li, rec));
                    rec.Published = true;
                    if (!rec.Indexed) Index(rec);
                }
            }
            return result;
        }

        /// <summary>Host: the current branch as one chunk with an anchor pose (for RunStart / join-in-progress).</summary>
        public static ChainChunk HostSnapshot(WorldLoader wl)
        {
            var chunk = new ChainChunk();
            var b = wl?.currentBranch;
            if (b?.levelTracker == null) return chunk;
            float off = GameAccess.WorldOffset(CL_GameManager.gMan);
            foreach (var li in b.levelTracker)
            {
                var lvl = li?.GetLevel();
                var rec = Rec(lvl);
                if (rec == null || !rec.Published) continue;
                if (chunk.Entries.Count == 0)
                {
                    chunk.HasAnchor = true;
                    chunk.AnchorPos = lvl.transform.position - Vector3.up * off;
                    chunk.AnchorRot = lvl.transform.rotation;
                }
                chunk.Entries.Add(BuildEntry(li, rec));
            }
            return chunk;
        }

        /// <summary>Host: verify a client's structure hash.</summary>
        public static void HostVerify(byte peer, ushort level, uint clientHash, Action<LevelMismatchMsg> sendMismatch, ref PeerHashStatus status)
        {
            if (!StaticIds.TryGetHash(level, out uint hostHash)) { status.Unknown++; return; }
            if (hostHash == clientHash) { status.Ok++; return; }
            status.Bad++;
            Mismatches++;
            ChainEntry entry = null;
            if (_byNet.TryGetValue(level, out var rec) && rec.Level != null)
            {
                var li = FindLevelInfo(WorldLoader.instance, rec.Level);
                if (li != null) entry = BuildEntry(li, rec);
            }
            CtLog.Error($"[World] !!! LEVEL STRUCTURE MISMATCH: peer {peer} level {level} host {hostHash:X8} client {clientHash:X8} ({entry}) — static ids in this level will not resolve correctly");
            sendMismatch(new LevelMismatchMsg { Level = level, HostHash = hostHash, ClientHash = clientHash, HostEntry = entry });
        }

        /// <summary>Client: the host reported a mismatch; log the difference between the host entry and ours.</summary>
        public static void ClientMismatch(in LevelMismatchMsg m)
        {
            Mismatches++;
            string mine = _byNet.TryGetValue(m.Level, out var rec) && rec.Forced != null ? rec.Forced.ToString() : "(not built from a host entry)";
            string live = rec?.Level != null
                ? $"live flip={(GameAccess.ML_flipped != null && GameAccess.ML_flipped(rec.Level) ? 1 : 0)} seed={(GameAccess.ML_levelSeed != null ? GameAccess.ML_levelSeed(rec.Level) : 0)}"
                : "level not present";
            CtLog.Error($"[World] !!! host reports structure mismatch on level {m.Level}: host {m.HostHash:X8} vs mine {m.ClientHash:X8}. host entry {m.HostEntry}; my entry {mine}; {live}");
        }
    }

    internal struct PeerHashStatus { public int Ok, Bad, Unknown; }
}
