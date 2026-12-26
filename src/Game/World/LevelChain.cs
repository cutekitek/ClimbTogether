using System;
using System.Collections;
using System.Collections.Generic;
using ClimbTogether.Game.Entities;
using ClimbTogether.Game.Interact;
using ClimbTogether.Networking;
using UnityEngine;
using BranchInfo = WorldLoader.BranchInfo;
using LevelInfo = WorldLoader.LevelInfo;
using GenerationParameters = WorldLoader.GenerationParameters;

namespace ClimbTogether.Game.World
{
    internal sealed class LevelRec
    {
        public M_Level Level;
        public int GameId = -1;
        public ushort NetLevel => LevelChain.ToNetLevel(GameId);
        public bool FlipCalled, Flipped;
        public bool Initialized, Indexed, Published;
        public uint Hash;
        public ChainEntry Forced;
        public ForcedGen Gen;
        public bool FlipApplied;
        public bool ApplyAnchor;
        public Vector3 AnchorPos;
        public Quaternion AnchorRot;
        public List<string> LoadStates;
    }

    internal sealed class ForcedGen
    {
        public BranchInfo Branch;
        public ChainChunk Chunk;
        public Queue<ChainEntry> Queue;
        public readonly HashSet<BranchInfo.LevelId> Fixed = new HashSet<BranchInfo.LevelId>();
        public readonly List<LevelRec> Recs = new List<LevelRec>();
        public bool First;
    }

    internal static class LevelChain
    {
        private static readonly Dictionary<M_Level, LevelRec> _recs = new Dictionary<M_Level, LevelRec>();
        private static readonly Dictionary<ushort, LevelRec> _byNet = new Dictionary<ushort, LevelRec>();
        private static readonly List<ForcedGen> _activeGens = new List<ForcedGen>();
        private static readonly HashSet<GenerationParameters> _passThrough = new HashSet<GenerationParameters>();

        public static readonly List<(ChainChunk chunk, float time)> Pending = new List<(ChainChunk, float)>();
        public static bool InitialGenDone;
        public static bool HoldForNewWorld;
        public static int GenRunning;
        public static bool HostResetPending;
        public static readonly List<(ushort id, uint hash)> PendingHashes = new List<(ushort, uint)>();
        public static int Mismatches;

        private static readonly List<BranchSnapshot> _initialBranches = new List<BranchSnapshot>();
        private static string _initialHostBranch = "";
        private static bool _rootMissing;

        public static IReadOnlyDictionary<ushort, LevelRec> Indexed => _byNet;

        public static ushort ToNetLevel(int gameId) => gameId < 0 ? LevelSpace.NoLevel : (ushort)((gameId + 1) & 0xFFFF);

        public static LevelRec Rec(M_Level l) => l != null && _recs.TryGetValue(l, out var r) ? r : null;


        public static IEnumerable<LevelInfo> AllLevelInfos(WorldLoader wl)
        {
            foreach (var b in WorldAccess.Branches(wl))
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
            foreach (var li in AllLevelInfos(wl)) if (WorldAccess.GameId(li) == id) return li;
            return null;
        }

        public static ushort NetLevelOf(LevelInfo li) => li == null ? LevelSpace.NoLevel : ToNetLevel(WorldAccess.GameId(li));

        public static bool TryGetLevel(ushort id, out M_Level lvl)
        {
            lvl = null;
            if (!_byNet.TryGetValue(id, out var r) || r.Level == null) return false;
            lvl = r.Level; return true;
        }

        private static ushort _lastLocate;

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

        public static ushort LocateNear(Vector3 world, float maxDist)
        {
            ushort id = Locate(world);
            if (id == LevelSpace.NoLevel || !_byNet.TryGetValue(id, out var r) || r.Level == null) return LevelSpace.NoLevel;
            Contains(r.Level, world, out float d);
            return d <= maxDist * maxDist ? id : LevelSpace.NoLevel;
        }

        private static bool Contains(M_Level l, Vector3 world, out float sqrDist)
        {
            var p = l.transform.worldToLocalMatrix.MultiplyPoint3x4(world);
            var b = l.GetLocalBounds();
            if (b.Contains(p)) { sqrDist = 0f; return true; }
            sqrDist = b.SqrDistance(p);
            return false;
        }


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
                    rec = new LevelRec { Level = lvl, GameId = WorldAccess.GameId(li), Initialized = true, FlipCalled = WorldAccess.ML_flipped != null && WorldAccess.ML_flipped(lvl) };
                    rec.Flipped = rec.FlipCalled;
                    _recs[lvl] = rec;
                }
                Index(rec);
            }
        }

        public static void ForgetAllIndices()
        {
            foreach (var rec in new List<LevelRec>(_byNet.Values)) Forget(rec);
            _byNet.Clear();
            foreach (var rec in _recs.Values) { rec.Indexed = false; rec.Published = false; }
            PendingHashes.Clear();
        }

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


        public static bool GenerateLevelsPrefix(WorldLoader wl, BranchInfo branch, ref GenerationParameters genParams, ref IEnumerator result)
        {
            if (Net.IsHost)
            {
                BranchSync.HostResolveGenerator(wl, branch, ref genParams);
                if (branch == null || branch.parentLevel == null || genParams == null || _hostWatched.Contains(genParams)) return true;
                result = HostWatchedGenerate(wl, branch, genParams);
                if (HiddenWorld.Stepping)
                {
                    HiddenWorld.Generate(wl, result);
                    result = Array.Empty<object>().GetEnumerator();
                }
                return false;
            }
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

        private static readonly HashSet<GenerationParameters> _hostWatched = new HashSet<GenerationParameters>();

        private static IEnumerator HostWatchedGenerate(WorldLoader wl, BranchInfo branch, GenerationParameters p)
        {
            IEnumerator inner = null;
            _hostWatched.Add(p);
            try { inner = WorldAccess.GenerateLevels(wl, branch, p); }
            catch (Exception e) { CtLog.Error($"[World] generation of branch {branch.id} could not start", e); }
            finally { _hostWatched.Remove(p); }
            if (inner == null) { ReleaseLoading(wl); yield break; }
            while (true)
            {
                object current;
                try
                {
                    if (!inner.MoveNext()) break;
                    current = inner.Current;
                }
                catch (Exception e)
                {
                    CtLog.Error($"[World] generation of branch {branch.id} failed; releasing the loading screen", e);
                    ReleaseLoading(wl);
                    yield break;
                }
                yield return current;
            }
        }

        private static void ReleaseLoading(WorldLoader wl)
        {
            try { if (wl != null && WorldAccess.WL_loading != null) WorldAccess.WL_loading(wl) = false; } catch (Exception e) { CtLog.Debug("[World] release loading: " + e.Message); }
            WorldLoader.isLoaded = true;
            try { CL_GameManager.SetLoading(false); } catch (Exception e) { CtLog.Debug("[World] release loading: " + e.Message); }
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
                    CtLog.Error($"[World] no host chunk for branch {branch?.id} (parent level {parentKey}) after {waited:F0}s; dropping the branch here");
                    try
                    {
                        var list = WorldAccess.WL_branches?.Invoke(wl);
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
                if (_initialBranches.Count > 0) yield return BuildInitialBranches(wl);
                InitialGenDone = true;
                RunLifecycle.OnClientWorldBuilt();
            }
        }

        internal static void SetInitialBranches(List<BranchSnapshot> branches, string hostBranch, bool rootMissing)
        {
            _initialBranches.Clear();
            if (branches != null) _initialBranches.AddRange(branches);
            _initialHostBranch = hostBranch ?? "";
            _rootMissing = rootMissing;
        }

        private static IEnumerator BuildInitialBranches(WorldLoader wl)
        {
            var list = _initialBranches.ToArray();
            string hostBranch = _initialHostBranch;
            _initialBranches.Clear();
            _initialHostBranch = "";
            foreach (var s in list)
            {
                if (s.Chunk == null || s.Chunk.Entries.Count == 0) { BranchSync.Stash(s.Created); continue; }
                Pending.Insert(0, (s.Chunk, Time.realtimeSinceStartup));
                if (!BranchSync.ApplySnapshot(s.Created))
                {
                    Pending.RemoveAll(p => p.chunk == s.Chunk);
                    CtLog.Warn($"[World] side branch {s.Created.BranchId} of the host cannot be built here (generator {s.Created.Generator})");
                    continue;
                }
                float t0 = Time.realtimeSinceStartup;
                while (true)
                {
                    yield return null;
                    var b = BranchSync.FindBranch(wl, s.Created.BranchId);
                    if (b == null || (b.levelTracker.Count > 0 && GenRunning == 0 && !WorldAccess.WorldLoaderLoading(wl))) break;
                    if (Time.realtimeSinceStartup - t0 > 30f) { CtLog.Warn($"[World] side branch {s.Created.BranchId} did not finish building"); break; }
                }
            }
            if (hostBranch.Length == 0) yield break;
            var host = BranchSync.FindBranch(wl, hostBranch);
            if (host == null || host == wl.currentBranch || host.levelTracker.Count == 0) yield break;
            CtLog.Info($"[World] the host is in side branch {host.id}: starting there");
            wl.ChangeBranch(host);
        }

        private static ChainChunk TakeChunkFor(bool isRoot, ushort parentKey, bool mergeRoot)
        {
            if (HoldForNewWorld) return null;
            for (int i = 0; i < Pending.Count; i++)
            {
                var c = Pending[i].chunk;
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

        public static void ClientDriveChunks()
        {
            if (!Net.IsClient || !InitialGenDone || HoldForNewWorld || GenRunning > 0 || Pending.Count == 0) return;
            var wl = WorldLoader.instance;
            if (wl == null) return;
            if (!wl.gameObject.activeInHierarchy)
            {
                for (int i = 0; i < Pending.Count; i++) Pending[i] = (Pending[i].chunk, Time.realtimeSinceStartup);
                return;
            }
            if (!WorldLoader.isLoaded || WorldAccess.WorldLoaderLoading(wl)) return;

            for (int i = Pending.Count - 1; i >= 0; i--)
                if (Pending[i].chunk.ParentLevel != LevelSpace.NoLevel && Time.realtimeSinceStartup - Pending[i].time > 120f)
                {
                    CtLog.Warn($"[World] dropping unclaimed branch chunk (parent level {Pending[i].chunk.ParentLevel}, {Pending[i].chunk.Entries.Count} levels)");
                    Pending.RemoveAt(i);
                }

            int idx = Pending.FindIndex(p => p.chunk.ParentLevel == LevelSpace.NoLevel
                                             || (p.chunk.PrevId >= 0 && FindByGameId(wl, p.chunk.PrevId) != null));
            if (idx < 0) return;
            var chunk = Pending[idx].chunk;
            Pending.RemoveAt(idx);
            if (chunk.Reset) _rootMissing = false;
            else if (_rootMissing && chunk.PrevId >= 0 && FindByGameId(wl, chunk.PrevId) == null)
            {
                CtLog.Warn($"[World] chunk after level #{chunk.PrevId} belongs to a path this client joined without; ignored");
                return;
            }

            BranchInfo branch;
            if (chunk.Reset)
            {
                CtLog.Info("[World] host regenerated its world: rebuilding");
                try { WorldAccess.WL_UnloadAllLevels?.Invoke(wl, null); } catch (Exception e) { CtLog.Error("[World] UnloadAllLevels", e); }
                UnloadSkyboxes();
                ReloadSpot.WorldReset();
                BranchSync.EndHold();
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

        internal static void UnloadSkyboxes()
        {
            int n = WorldLoader.SkyboxManager.activeSkyboxes?.Count ?? 0;
            try { WorldLoader.SkyboxManager.UnloadSkyboxes(); }
            catch (Exception e) { CtLog.Error("[World] UnloadSkyboxes", e); return; }
            if (n > 0) CtLog.Info($"[World] {n} skybox(es) of the previous world removed");
        }

        private static IEnumerator ForcedGenerate(WorldLoader wl, BranchInfo branch, ChainChunk chunk)
        {
            var holders = new List<M_Level.LevelAssetHolder>();
            var entries = new List<ChainEntry>();
            foreach (var e in chunk.Entries)
            {
                var h = CL_AssetManager.GetLevelAsset(e.Level);
                if (h == null) { CtLog.Error($"[World] level asset '{e.Level}' missing on this machine (content mismatch); skipping #{e.Id}"); continue; }
                if (!string.IsNullOrEmpty(e.Region)) h.region = CL_AssetManager.GetRegionAsset(e.Region);
                if (!string.IsNullOrEmpty(e.SubRegion)) h.subregion = CL_AssetManager.GetSubregionAsset(e.SubRegion);
                holders.Add(h); entries.Add(e);
            }
            if (holders.Count == 0) { CtLog.Warn("[World] empty chunk"); yield break; }

            var gen = new ForcedGen
            {
                Branch = branch, Chunk = chunk, Queue = new Queue<ChainEntry>(entries),
                First = branch.levelTracker != null && branch.levelTracker.Count == 0,
            };
            var p = new GenerationParameters
            {
                generationType = GenerationParameters.GenerationType.replace, preloadLevels = holders,
                setPlayerPositionToStartLevel = chunk.MovePlayers && ENT_Player.playerObject != null && !ENT_Player.playerObject.dead,
            };
            _passThrough.Add(p);
            _activeGens.Add(gen);
            GenRunning++;
            CtLog.Info($"[World] building {entries.Count} host levels (#{entries[0].Id}..#{entries[entries.Count - 1].Id}) into branch {branch.id}");
            IEnumerator inner = null;
            try { inner = WorldAccess.GenerateLevels(wl, branch, p); }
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
                if (WorldAccess.ML_isPausingGeneration != null) WorldAccess.ML_isPausingGeneration(rec.Level) = rec.Forced.Pausing;
                var li = FindLevelInfo(wl, rec.Level);
                if (li != null) li.stopLevel = rec.Forced.StopLevel;
                if (!rec.Indexed) Index(rec);
            }
            if (gen.Queue.Count > 0)
                CtLog.Error($"[World] {gen.Queue.Count} host levels were not instantiated (first missing #{gen.Queue.Peek().Id})");
        }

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
                if (g.Queue.Count == 0 || WorldAccess.BI_levelIDs == null) continue;
                var ids = WorldAccess.BI_levelIDs(g.Branch);
                var last = ids != null && ids.Count > 0 ? ids[ids.Count - 1] : null;
                if (last != null && !g.Fixed.Contains(last)) { gen = g; levelId = last; }
            }

            if (gen == null)
            {
                rec.GameId = wl != null && WorldAccess.WL_idCounter != null ? WorldAccess.WL_idCounter(wl) - 1 : -1;
                return;
            }

            var e = gen.Queue.Dequeue();
            gen.Fixed.Add(levelId);
            gen.Recs.Add(rec);
            rec.Forced = e; rec.Gen = gen; rec.GameId = e.Id;
            levelId.id = e.Id; levelId.level = e.Level; levelId.region = e.Region ?? ""; levelId.subRegion = e.SubRegion ?? "";
            if (wl != null && WorldAccess.WL_idCounter != null) WorldAccess.WL_idCounter(wl) = e.Id + 1;
            if (!string.IsNullOrEmpty(e.Region)) { var ra = CL_AssetManager.GetRegionAsset(e.Region); if (ra != null) r = ra; }
            if (!string.IsNullOrEmpty(e.SubRegion)) { var sa = CL_AssetManager.GetSubregionAsset(e.SubRegion); if (sa != null) s = sa; }
            if (gen.First && gen.Recs.Count == 1 && gen.Chunk.HasAnchor)
            {
                rec.ApplyAnchor = true;
                rec.AnchorPos = gen.Chunk.AnchorPos;
                rec.AnchorRot = gen.Chunk.AnchorRot;
            }
        }

        public static void OnSpawnPostfix(M_Level lvl)
        {
            var rec = Rec(lvl);
            if (rec?.Forced == null) return;
            var e = rec.Forced;
            if (WorldAccess.ML_safeAreaID != null) WorldAccess.ML_safeAreaID(lvl) = e.SafeAreaId;
            if (WorldAccess.SafeAreaCount < e.SafeAreaId) WorldAccess.SafeAreaCount = e.SafeAreaId;
            if (e.FlipCalled)
            {
                lvl.transform.localScale = e.Flipped ? new Vector3(-1f, 1f, 1f) : Vector3.one;
                lvl.SetFlipped(e.Flipped);
            }
            rec.FlipApplied = true;
            if (e.LoadStates != null) foreach (var s in e.LoadStates) lvl.AddEnableLoadState(s);
        }

        public static void NoteLoadState(M_Level lvl, string s)
        {
            var rec = Rec(lvl);
            if (rec == null || string.IsNullOrEmpty(s) || lvl.loadStates == null || !lvl.loadStates.Exists(x => x != null && x.name == s)) return;
            if (rec.LoadStates == null) rec.LoadStates = new List<string>();
            if (!rec.LoadStates.Contains(s)) rec.LoadStates.Add(s);
        }

        public static void ClientPlayLoadState(M_Level lvl, string s)
        {
            var state = lvl != null && lvl.loadStates != null ? lvl.loadStates.Find(x => x != null && x.name == s) : null;
            if (state?.stateEvent == null) return;
            CtLog.Info($"[World] load state '{s}' of the host's level {lvl.name} applied");
            var mass = DEN_DeathFloor.instance;
            Vector3 pos = default; float speed = 0f, mult = 0f; bool active = false, rubber = false;
            if (mass != null)
            {
                pos = mass.transform.position; speed = mass.speed; mult = MassNet.SpeedMult(mass);
                active = MassNet.Active(mass); rubber = MassNet.Rubberband(mass);
            }
            try { using (InteractScope.Apply()) state.stateEvent.Invoke(); }
            catch (Exception e) { CtLog.Error($"[World] load state '{s}' in {lvl.name}", e); }
            finally
            {
                if (mass != null)
                {
                    mass.transform.position = pos; mass.speed = speed; MassNet.SpeedMult(mass) = mult;
                    MassNet.Active(mass) = active; MassNet.Rubberband(mass) = rubber;
                }
            }
        }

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

        public static void LevelHierarchyReady(GameObject g)
        {
            if (g == null) return;
            var lvl = g.GetComponent<M_Level>();
            var rec = Rec(lvl);
            if (rec == null) return;
            if (rec.ApplyAnchor)
            {
                rec.ApplyAnchor = false;
                float off = WorldAccess.WorldOffset(CL_GameManager.gMan);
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

        public static bool InForcedGen(M_Level lvl) => _activeGens.Count > 0 && Rec(lvl)?.Gen != null;

        public static void OnLevelDestroyed(LevelInfo li)
        {
            var lvl = li?.GetLevel();
            if (lvl == null || !_recs.TryGetValue(lvl, out var rec)) return;
            Forget(rec);
            _recs.Remove(lvl);
        }


        public static ChainEntry BuildEntry(LevelInfo li, LevelRec rec)
        {
            var lvl = li.GetLevel();
            var id = WorldAccess.LI_levelID?.Invoke(li);
            if (id != null && string.IsNullOrEmpty(id.level)) id.level = lvl.levelName ?? "";
            return new ChainEntry
            {
                Id = id != null ? id.id : rec.GameId,
                Level = id?.level ?? "",
                Region = id?.region ?? "",
                SubRegion = id?.subRegion ?? "",
                Flipped = WorldAccess.ML_flipped != null ? WorldAccess.ML_flipped(lvl) : rec.Flipped,
                FlipCalled = rec.FlipCalled,
                StopLevel = li.stopLevel,
                Pausing = WorldAccess.ML_isPausingGeneration != null && WorldAccess.ML_isPausingGeneration(lvl),
                LevelSeed = WorldAccess.ML_levelSeed != null ? WorldAccess.ML_levelSeed(lvl) : 0,
                SafeAreaId = WorldAccess.ML_safeAreaID != null ? WorldAccess.ML_safeAreaID(lvl) : 0,
                LoadStates = rec.LoadStates,
            };
        }

        public static List<ChainChunk> HostCollect(WorldLoader wl)
        {
            List<ChainChunk> result = null;
            if (wl == null || WorldAccess.WorldLoaderLoading(wl)) return null;
            foreach (var b in WorldAccess.Branches(wl))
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
                            PrevId = i > 0 ? WorldAccess.GameId(t[i - 1]) : -1,
                            ParentLevel = b.parentLevel != null ? NetLevelOf(b.parentLevel) : LevelSpace.NoLevel,
                        };
                        if (HostResetPending && b == wl.currentBranch && i == 0)
                        {
                            cur.Reset = true; HostResetPending = false;
                            cur.MovePlayers = WorldJump.TakeMovesPlayers();
                            cur.HasAnchor = true;
                            cur.AnchorPos = lvl.transform.position - Vector3.up * WorldAccess.WorldOffset(CL_GameManager.gMan);
                            cur.AnchorRot = lvl.transform.rotation;
                        }
                        (result ?? (result = new List<ChainChunk>())).Add(cur);
                    }
                    cur.Entries.Add(BuildEntry(li, rec));
                    rec.Published = true;
                    if (!rec.Indexed) Index(rec);
                }
            }
            return result;
        }

        public static ChainChunk HostBranchChunk(BranchInfo b)
        {
            var t = b?.levelTracker;
            if (t == null || t.Count == 0 || b.parentLevel == null) return null;
            var chunk = new ChainChunk { PrevId = -1, ParentLevel = NetLevelOf(b.parentLevel) };
            for (int i = 0; i < t.Count; i++)
            {
                var rec = Rec(t[i]?.GetLevel());
                if (rec == null || !rec.Published) break;
                if (i == 0) Anchor(chunk, rec.Level);
                chunk.Entries.Add(BuildEntry(t[i], rec));
            }
            return chunk.Entries.Count > 0 ? chunk : null;
        }

        private static void Anchor(ChainChunk chunk, M_Level first)
        {
            chunk.HasAnchor = true;
            chunk.AnchorPos = first.transform.position - Vector3.up * WorldAccess.WorldOffset(CL_GameManager.gMan);
            chunk.AnchorRot = first.transform.rotation;
        }

        public static BranchInfo HostTopBranch(WorldLoader wl)
        {
            var b = wl != null ? wl.currentBranch : null;
            for (int depth = 0; b != null && depth < 16; depth++)
            {
                var p = b.parentLevel;
                var rec = Rec(p?.GetLevel());
                if (rec == null || !rec.Published || p.branch?.levelTracker == null || !p.branch.levelTracker.Contains(p) || !BranchSync.TryGetCreated(b, out _)) break;
                b = p.branch;
            }
            return b;
        }

        public static List<BranchSnapshot> HostSideBranches(WorldLoader wl, BranchInfo top)
        {
            var list = new List<BranchSnapshot>();
            foreach (var b in WorldAccess.Branches(wl))
            {
                if (b == top || b.parentLevel?.GetLevel() == null || !BranchSync.TryGetCreated(b, out var created)) continue;
                list.Add(new BranchSnapshot { Created = created, Chunk = HostBranchChunk(b) });
            }
            return list;
        }

        public static ChainChunk HostSnapshot(BranchInfo b)
        {
            var chunk = new ChainChunk();
            if (b?.levelTracker == null) return chunk;
            foreach (var li in b.levelTracker)
            {
                var lvl = li?.GetLevel();
                var rec = Rec(lvl);
                if (rec == null || !rec.Published) continue;
                if (chunk.Entries.Count == 0)
                    Anchor(chunk, lvl);
                chunk.Entries.Add(BuildEntry(li, rec));
            }
            return chunk;
        }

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

        public static void ClientMismatch(in LevelMismatchMsg m)
        {
            Mismatches++;
            string mine = _byNet.TryGetValue(m.Level, out var rec) && rec.Forced != null ? rec.Forced.ToString() : "(not built from a host entry)";
            string live = rec?.Level != null
                ? $"live flip={(WorldAccess.ML_flipped != null && WorldAccess.ML_flipped(rec.Level) ? 1 : 0)} seed={(WorldAccess.ML_levelSeed != null ? WorldAccess.ML_levelSeed(rec.Level) : 0)}"
                : "level not present";
            CtLog.Error($"[World] !!! host reports structure mismatch on level {m.Level}: host {m.HostHash:X8} vs mine {m.ClientHash:X8}. host entry {m.HostEntry}; my entry {mine}; {live}");
        }
    }

    internal struct PeerHashStatus { public int Ok, Bad, Unknown; }
}
