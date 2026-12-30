using System;
using System.Collections;
using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;
using BranchInfo = WorldLoader.BranchInfo;
using LevelInfo = WorldLoader.LevelInfo;

namespace ClimbTogether.Game.World
{
    internal static class BranchSync
    {
        private static readonly AccessTools.FieldRef<UT_BranchGenerator, PcgRandom> BG_rng = GameReflection.Ref<UT_BranchGenerator, PcgRandom>("rng");
        private static readonly AccessTools.FieldRef<UT_BranchGenerator, M_GenerationBranch> BG_selected = GameReflection.Ref<UT_BranchGenerator, M_GenerationBranch>("selectedBranch");

        private static readonly Dictionary<NetId, string> _branchOf = new Dictionary<NetId, string>();
        private static readonly Dictionary<NetId, BranchCreatedMsg> _createdMsg = new Dictionary<NetId, BranchCreatedMsg>();
        private static readonly HashSet<NetId> _pendingSwitch = new HashSet<NetId>();
        private static readonly List<(BranchCreatedMsg msg, float time)> _stash = new List<(BranchCreatedMsg, float)>();
        private static readonly Dictionary<BranchInfo, WorldGenerator> _generatorOf = new Dictionary<BranchInfo, WorldGenerator>();
        private static readonly HashSet<string> _walkIn = new HashSet<string>();
        private static readonly List<(UT_BranchGenerator g, NetId id, bool local)> _hostDeferred = new List<(UT_BranchGenerator, NetId, bool)>();

        internal static bool WorldShown() { var wl = WorldLoader.instance; return wl != null && wl.gameObject.activeInHierarchy; }
        public static int Created, Requests;

        public static void Init()
        {
            Net.On<BranchRequestMsg>(OnRequest);
            Net.On<BranchCreatedMsg>(OnCreated);
        }

        public static void Reset()
        {
            _branchOf.Clear(); _createdMsg.Clear(); _pendingSwitch.Clear(); _generatorOf.Clear(); _hostDeferred.Clear(); _walkIn.Clear();
            _stash.RemoveAll(x => x.msg.RunId != RunLifecycle.FollowedRunId);
            EndHold();
        }


        private static bool _holding;
        private static Vector3 _holdPos;
        private static float _holdUntil;

        private static void BeginHold(UT_BranchGenerator g)
        {
            var p = ENT_Player.playerObject;
            if (g == null || !g.teleportPlayerIntoBranch || p == null || p.dead) return;
            Hold($"branch generator {g.name} switches them", 90f);
        }

        internal static void Hold(string until, float seconds)
        {
            var p = ENT_Player.playerObject;
            if (p == null || p.dead) return;
            _holdUntil = Time.realtimeSinceStartup + seconds;
            if (_holding) return;
            _holding = true;
            _holdPos = p.transform.position;
            p.Lock();
            CtLog.Info($"[World] holding the local player at {_holdPos} until {until}");
        }

        private static void TickHold()
        {
            if (!_holding) return;
            var p = ENT_Player.playerObject;
            if (p == null || p.dead || !Net.Active || Time.realtimeSinceStartup > _holdUntil) { EndHold(); _pendingSwitch.Clear(); return; }
            if (!p.IsLocked()) p.Lock();
            if ((p.transform.position - _holdPos).sqrMagnitude > 1f) p.Teleport(_holdPos);
        }

        internal static void EndHold()
        {
            if (!_holding) return;
            _holding = false;
            var p = ENT_Player.playerObject;
            if (p != null && !p.dead) p.UnLock();
        }


        public static bool GeneratePrefix(UT_BranchGenerator g)
        {
            if (!Net.Active || g == null) return true;
            if (Interact.Doors.GateOwnsGenerate) return false;
            var wl = WorldLoader.instance;
            if (wl == null || g.branch == null || g.branch.Count == 0) return true;
            bool local;
            if (HadalDiverSync.InExit) local = true;
            else if (Interact.TriggerActor.TryGet(g.transform, out byte actor))
            {
                local = actor == Net.LocalPeer;
                if (!local)
                {
                    if (Net.IsHost && RunLifecycle.Followers.Contains(actor) && StaticIds.TryGet(g, out var pid) && !_branchOf.ContainsKey(pid))
                    {
                        CtLog.Info($"[World] branch generator {g.name} fired by peer {actor}'s proxy: generating it for them");
                        HostGenerate(g, pid, local: false);
                    }
                    else CtLog.Debug($"[World] branch generator {g.name} fired by peer {actor}'s proxy: ignored here");
                    return false;
                }
            }
            else local = TriggeredByLocalPlayer(g);
            if (local && ENT_Player.playerObject != null && ENT_Player.playerObject.dead)
            {
                CtLog.Info($"[World] ignoring branch generator {g.name}: the local player is dead (spectating)");
                return false;
            }
            if (g.unparentAndDestroyAfterSwitch && g.transform.parent != null) g.transform.parent = null;
            if (!StaticIds.TryGet(g, out var id))
            {
                CtLog.Warn($"[World] branch generator '{g.name}' has no static id; {(Net.IsHost && local ? "generating for the host only" : "ignored")}");
                if (Net.IsHost && local) HostGenerate(g, NetId.None, local: true);
                return false;
            }
            if (_branchOf.TryGetValue(id, out var existing))
            {
                if (local) StartSwitch(g, existing);
                return false;
            }
            if (Net.IsHost) HostGenerate(g, id, local);
            else if (local && _pendingSwitch.Add(id))
            {
                BeginHold(g);
                var cfg = RunLifecycle.ClientConfig;
                Net.Send(new BranchRequestMsg { RunId = cfg?.RunId ?? 0, Generator = id }, Target.Host);
                CtLog.Info($"[World] requested branch from generator {id} ({g.name})");
            }
            return false;
        }

        private static bool TriggeredByLocalPlayer(UT_BranchGenerator g)
        {
            var pos = (g.startTransform != null ? g.startTransform : g.transform).position;
            var me = ENT_Player.GetPlayer();
            if (me == null) return false;
            float mine = (me.transform.position - pos).sqrMagnitude;
            foreach (var p in PlayerRegistry.InRun)
            {
                if (p == null || p.IsLocal) continue;
                if ((p.Position - pos).sqrMagnitude < mine - 0.25f) return false;
            }
            return true;
        }

        private static void OnRequest(BranchRequestMsg m, MessageContext ctx)
        {
            if (!Net.IsHost || m.RunId != RunLifecycle.RunId || !RunLifecycle.Followers.Contains(ctx.Sender)) return;
            Requests++;
            if (_branchOf.ContainsKey(m.Generator))
            {
                if (ResendBranch(ctx.Sender, m.Generator)) return;
                _branchOf.Remove(m.Generator);
                _createdMsg.Remove(m.Generator);
            }
            if (!StaticIds.TryResolve(m.Generator, out var t) || t == null) { CtLog.Warn($"[World] peer {ctx.Sender} requested a branch from unknown generator {m.Generator}"); return; }
            var g = t.GetComponent<UT_BranchGenerator>();
            if (g == null || g.branch == null || g.branch.Count == 0) { CtLog.Warn($"[World] peer {ctx.Sender} requested a branch from {m.Generator}, which is not a branch generator"); return; }
            CtLog.Info($"[World] peer {ctx.Sender} entered branch generator {g.name}: generating it");
            HostGenerate(g, m.Generator, local: false);
        }


        private static bool ResendBranch(byte peer, NetId generator)
        {
            var wl = WorldLoader.instance;
            if (!_createdMsg.TryGetValue(generator, out var msg) || wl == null) return false;
            var b = FindBranch(wl, msg.BranchId);
            var chunk = b != null ? LevelChain.HostBranchChunk(b) : null;
            if (chunk == null && b != null)
            {
                Net.Send(msg, Target.ToPeer(peer));
                CtLog.Info($"[World] branch request for {generator}: branch {msg.BranchId} exists here without a sendable chunk; resent its announcement to peer {peer}");
                return true;
            }
            if (chunk == null) { CtLog.Info($"[World] branch request for {generator}: branch {msg.BranchId} is gone here; generating it again"); return false; }
            Net.Send(new ChainChunkMsg { RunId = RunLifecycle.RunId, Chunk = chunk }, Target.ToPeer(peer));
            Net.Send(msg, Target.ToPeer(peer));
            CtLog.Info($"[World] branch request for {generator}: resent branch {msg.BranchId} ({chunk.Entries.Count} levels) to peer {peer}");
            return true;
        }

        private static void HostGenerate(UT_BranchGenerator g, NetId id, bool local)
        {
            bool hidden = !WorldShown();
            if (hidden && (local || !HiddenWorld.CanStep(WorldLoader.instance)))
            {
                int i = _hostDeferred.FindIndex(x => x.g == g);
                if (i >= 0) { if (local) _hostDeferred[i] = (g, id, true); }
                else { _hostDeferred.Add((g, id, local)); CtLog.Info($"[World] world hidden here: branch from {g.name} is generated once it is shown"); }
                return;
            }
            int index = 0;
            if (BG_rng != null) { ref var rng = ref BG_rng(g); index = rng.NextRange(0, g.branch.Count); }
            index = Mathf.Clamp(index, 0, g.branch.Count - 1);
            var sel = UnityEngine.Object.Instantiate(g.branch[index]);
            sel.id += Time.frameCount;
            if (!CreateBranch(g, sel)) return;
            if (!id.IsNone)
            {
                _branchOf[id] = sel.id;
                var msg = new BranchCreatedMsg { RunId = RunLifecycle.RunId, Generator = id, Index = (byte)index, BranchId = sel.id };
                _createdMsg[id] = msg;
                foreach (var peer in RunLifecycle.Followers) Net.Send(msg, Target.ToPeer(peer));
            }
            Created++;
            CtLog.Info($"[World] generated branch {sel.id} from {g.name} ({(local ? "host player" : "for a client")}{(hidden ? ", world hidden here" : "")})");
            if (local) StartSwitch(g, sel.id);
        }

        private static bool CreateBranch(UT_BranchGenerator g, M_GenerationBranch sel)
        {
            var wl = WorldLoader.instance;
            if (wl == null || g.currentLevel == null) { CtLog.Warn($"[World] branch generator {g.name} has no level"); return false; }
            sel.currentLevel = g.currentLevel;
            if (BG_selected != null) BG_selected(g) = sel;
            var owner = LevelChain.FindLevelInfo(wl, g.currentLevel)?.branch;
            var saved = wl.currentBranch;
            try
            {
                if (owner != null) wl.currentBranch = owner;
                HiddenWorld.Step(wl, () => wl.GenerateBranchFromLevel(g.currentLevel, g.startTransform, sel, sel));
            }
            catch (Exception e) { CtLog.Error($"[World] GenerateBranchFromLevel {sel.id}", e); return false; }
            finally { wl.currentBranch = saved; }
            var bi = FindBranch(wl, sel.id);
            if (bi != null) _generatorOf[bi] = sel;
            if (!g.teleportPlayerIntoBranch) _walkIn.Add(sel.id);
            if (g.deleteRootBranch || g.deleteRootLevelAfterTeleporting) FollowHost.MarkPrune(sel.id);
            return true;
        }

        private static void OnCreated(BranchCreatedMsg m, MessageContext ctx)
        {
            if (!Net.IsClient || !ctx.FromHost) return;
            var cfg = RunLifecycle.ClientConfig;
            if (cfg == null || m.RunId != cfg.RunId) return;
            if (!LevelChain.InitialGenDone || !TryApplyCreated(m)) _stash.Add((m, Time.realtimeSinceStartup));
        }

        internal static bool TryGetCreated(BranchInfo b, out BranchCreatedMsg msg)
        {
            foreach (var m in _createdMsg.Values) if (b != null && m.BranchId == b.id) { msg = m; return true; }
            msg = default;
            return false;
        }

        internal static bool ApplySnapshot(BranchCreatedMsg m) => !_branchOf.ContainsKey(m.Generator) && TryApplyCreated(m);

        internal static void Stash(BranchCreatedMsg m) => _stash.Add((m, Time.realtimeSinceStartup));

        private static bool TryApplyCreated(BranchCreatedMsg m)
        {
            if (_branchOf.ContainsKey(m.Generator)) return true;
            if (!WorldShown()) return false;
            if (!StaticIds.TryResolve(m.Generator, out var t) || t == null) return false;
            var g = t.GetComponent<UT_BranchGenerator>();
            if (g == null || g.branch == null || m.Index >= g.branch.Count)
            {
                CtLog.Error($"[World] host branch {m.BranchId}: generator {m.Generator} does not match on this machine");
                return true;
            }
            var sel = UnityEngine.Object.Instantiate(g.branch[m.Index]);
            sel.id = m.BranchId;
            _branchOf[m.Generator] = m.BranchId;
            CtLog.Info($"[World] host created branch {m.BranchId} from {g.name}: building it");
            if (!CreateBranch(g, sel)) return true;
            if (_pendingSwitch.Remove(m.Generator)) StartSwitch(g, m.BranchId);
            return true;
        }

        public static void Update()
        {
            TickHold();
            if (Net.IsHost && _hostDeferred.Count > 0 && WorldShown())
            {
                var list = _hostDeferred.ToArray();
                _hostDeferred.Clear();
                foreach (var (g, id, local) in list)
                {
                    if (g == null) continue;
                    if (!id.IsNone && _branchOf.TryGetValue(id, out var existing)) { if (local) StartSwitch(g, existing); }
                    else HostGenerate(g, id, local);
                }
            }
            if (!Net.IsClient || _stash.Count == 0) return;
            if (!LevelChain.InitialGenDone || !WorldShown())
            {
                for (int i = 0; i < _stash.Count; i++) _stash[i] = (_stash[i].msg, Time.realtimeSinceStartup);
                return;
            }
            for (int i = 0; i < _stash.Count; i++)
            {
                var (msg, time) = _stash[i];
                if (TryApplyCreated(msg)) { _stash.RemoveAt(i--); continue; }
                if (Time.realtimeSinceStartup - time > 60f)
                {
                    CtLog.Warn($"[World] dropping host branch {msg.BranchId}: generator {msg.Generator} never appeared here");
                    _stash.RemoveAt(i--);
                }
            }
        }

        internal static void ForgetGenerator(WorldLoader wl)
        {
            if (wl == null) return;
            if (wl.currentBranch != null) _generatorOf.Remove(wl.currentBranch);
            wl.ClearCurrentGenerator();
        }

        public static void HostResolveGenerator(WorldLoader wl, BranchInfo branch, ref WorldLoader.GenerationParameters p)
        {
            if (!Net.IsHost || branch == null) return;
            if (p == null) p = new WorldLoader.GenerationParameters();
            if (p.forceResetGeneratorToGamemode) return;
            if (p.generator != null) { _generatorOf[branch] = p.generator; return; }
            if (_generatorOf.TryGetValue(branch, out var g) && g != null) p.generator = g;
            else if (branch.parentLevel == null && _generatorOf.Count > 0 && CL_GameManager.gamemode != null)
                p.generator = CL_GameManager.gamemode;
        }


        private static void StartSwitch(UT_BranchGenerator g, string branchId)
        {
            var wl = WorldLoader.instance;
            Plugin.StartRoutine(SwitchRoutine(g, branchId));
        }

        private static IEnumerator SwitchRoutine(UT_BranchGenerator g, string branchId)
        {
            BeginHold(g);
            yield return new WaitForSeconds(0.3f);
            var wl = WorldLoader.instance;
            float t0 = Time.realtimeSinceStartup;
            BranchInfo b;
            while (wl == null || (b = FindBranch(wl, branchId)) == null || b.levelTracker == null || b.levelTracker.Count == 0
                   || CL_GameManager.IsLoading() || WorldAccess.WorldLoaderLoading(wl) || !WorldLoader.isLoaded)
            {
                if (!Net.Active || Time.realtimeSinceStartup - t0 > 90f)
                {
                    CtLog.Warn($"[World] branch {branchId} never became available here; not switching");
                    EndHold();
                    yield break;
                }
                yield return null;
                wl = WorldLoader.instance;
            }
            if (g == null) { EndHold(); wl.ChangeBranch(b); yield break; }
            CtLog.Info($"[World] local player enters branch {branchId} (teleport={g.teleportPlayerIntoBranch}, switch={g.switchToBranchAfterGenerating})");
            var first = b.levelTracker[0].GetLevel();
            if (g.teleportPlayerIntoBranch && first != null)
            {
                wl.ChangeBranch(b);
                first.SetAsCurrentLevel();
                var rot = first.GetSpawnPositionTransform().rotation;
                var pos = first.GetSpawnPosition();
                EndHold();
                ENT_Player.playerObject.Teleport(pos, rot);
            }
            EndHold();
            if (g.deleteRootBranch || g.deleteRootLevelAfterTeleporting) FollowHost.MarkPrune(branchId);
            if (g.switchToBranchAfterGenerating)
            {
                if (g.deleteRootBranch) wl.DeleteOtherBranches(b.id);
                wl.ChangeBranch(b);
            }
            if (g.deleteRootLevelAfterTeleporting && g.currentLevel != null)
            {
                wl.DeleteOtherBranches();
                if (first != null) first.SetAsCurrentLevel();
                try { wl.UnloadPreviousLevels(); } catch (Exception e) { CtLog.Warn("[World] UnloadPreviousLevels after branch switch: " + e.Message); }
                WorldLoader.SkyboxManager.UnloadSkyboxes();
            }
            yield return new WaitForSeconds(0.3f);
            if (g != null && g.unparentAndDestroyAfterSwitch) UnityEngine.Object.Destroy(g.gameObject);
        }

        internal static bool HostGenerated(BranchInfo b) => b != null && _branchOf.ContainsValue(b.id);

        internal static BranchInfo FindBranch(WorldLoader wl, string id)
        {
            foreach (var b in WorldAccess.Branches(wl)) if (b.id == id) return b;
            return null;
        }


        internal static bool Occupied(WorldLoader wl, BranchInfo b)
        {
            if (b == null) return false;
            var cur = wl.currentBranch;
            if (b == cur) return true;
            Streaming.RebuildMaps(wl);
            foreach (var p in PlayerRegistry.InRun)
            {
                if (p == null) continue;
                var li = p.Alive ? Streaming.LevelInfoOf(p) : DeathLevelInfo(p);
                if (li != null && li.branch == b) return true;
            }
            return false;
        }

        private static LevelInfo DeathLevelInfo(NetPlayer p)
        {
            if (p.DeathLevel == LevelSpace.NoLevel || !LevelChain.TryGetLevel(p.DeathLevel, out var lvl)) return null;
            return Streaming.LevelInfoOf(lvl);
        }

        internal static void OldPathCleared(BranchInfo b) { if (b != null) _walkIn.Remove(b.id); }

        internal static bool NeedsOldPath(WorldLoader wl, BranchInfo b)
        {
            if (b?.levelTracker == null || !_walkIn.Contains(b.id)) return false;
            Streaming.RebuildMaps(wl);
            foreach (var p in PlayerRegistry.InRun)
            {
                if (p == null || !p.Alive) continue;
                var li = Streaming.LevelInfoOf(p);
                for (int depth = 0; li != null && li.branch != b && depth < 16; depth++) li = li.branch?.parentLevel;
                if (li == null || b.levelTracker.IndexOf(li) < 1) return true;
            }
            return false;
        }

        public static void SafeDeleteOthers(WorldLoader wl, Func<BranchInfo, bool> keep, bool ignoreCurrentLevel)
        {
            var list = WorldAccess.WL_branches != null ? WorldAccess.WL_branches(wl) : null;
            if (list == null) return;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                var b = list[i];
                if (b == null || keep(b)) continue;
                if (Occupied(wl, b)) { CtLog.Info($"[World] keeping branch {b.id}: a player is in it or died in it"); continue; }
                CtLog.Info($"[World] pruning branch {b.id}");
                wl.DeleteBranch(b, ignoreCurrentLevel);
            }
        }
    }

    [HarmonyPatch(typeof(UT_BranchGenerator), nameof(UT_BranchGenerator.Generate))]
    internal static class Patch_UT_BranchGenerator_Generate
    {
        private static bool Prefix(UT_BranchGenerator __instance) => BranchSync.GeneratePrefix(__instance);
    }

    [HarmonyPatch(typeof(WorldLoader), nameof(WorldLoader.DeleteOtherBranches), new Type[0])]
    internal static class Patch_WorldLoader_DeleteOtherBranches
    {
        private static bool Prefix(WorldLoader __instance)
        {
            if (!Net.Active) return true;
            var cur = __instance.currentBranch;
            BranchSync.OldPathCleared(cur);
            BranchSync.SafeDeleteOthers(__instance, b => b == cur, ignoreCurrentLevel: false);
            return false;
        }
    }

    [HarmonyPatch(typeof(WorldLoader), nameof(WorldLoader.DeleteOtherBranches), new[] { typeof(string) })]
    internal static class Patch_WorldLoader_DeleteOtherBranchesById
    {
        private static bool Prefix(WorldLoader __instance, string id)
        {
            if (!Net.Active) return true;
            if (BranchSync.NeedsOldPath(__instance, BranchSync.FindBranch(__instance, id))) return false;
            BranchSync.SafeDeleteOthers(__instance, b => b.id == id, ignoreCurrentLevel: true);
            return false;
        }
    }

    [NetMessage(MsgIds.WorldBase + 14, RateLimit = 4)]
    public struct BranchRequestMsg : INetMessage
    {
        public uint RunId; public NetId Generator;
        public void Write(BitWriter w) { w.WriteVarUInt(RunId); Generator.Write(w); }
        public void Read(BitReader r) { RunId = r.ReadVarUInt(); Generator = NetId.Read(r); }
    }

    [NetMessage(MsgIds.WorldBase + 15, HostOnly = true)]
    public struct BranchCreatedMsg : INetMessage
    {
        public uint RunId; public NetId Generator; public byte Index; public string BranchId;
        public void Write(BitWriter w) { w.WriteVarUInt(RunId); Generator.Write(w); w.WriteByte(Index); w.WriteString(BranchId ?? "", 128); }
        public void Read(BitReader r) { RunId = r.ReadVarUInt(); Generator = NetId.Read(r); Index = r.ReadByte(); BranchId = r.ReadString(128); }
    }
}
