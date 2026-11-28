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
    /// <summary>
    /// Host-driven side branches (secret shortcuts, teleport branches) in a session.
    /// <para>Vanilla: a trigger in the level calls UT_BranchGenerator.Generate on the local machine, which generates a
    /// branch (BranchInfo + levels) and 0.3 s later switches the world to it and, with deleteRootBranch, deletes the
    /// main path. In a session that broke the world: only the triggering machine knew about the branch, a client
    /// switched into an empty branch while waiting for a host chunk that never came (NRE in GetLevelIdsAfterRegion,
    /// "No Rooms Left") and deleted the levels its teammates (and the death mass) were in.</para>
    /// <para>Now:</para>
    /// <list type="bullet">
    /// <item>The host generates every branch (its own trigger or a client's BranchRequest) and announces it
    /// (BranchCreated: generator static id, chosen branch, branch id). Every client creates the same BranchInfo and
    /// builds its levels from the host chunk, so the branch exists on every machine.</item>
    /// <item>Only the player who went through the trigger switches into the branch (teleport / ChangeBranch), after
    /// its levels exist locally. Others keep their branch; vanilla LoadUnload switches the current branch of a machine
    /// when its own player walks across.</item>
    /// <item>DeleteOtherBranches never deletes a branch somebody is in.</item>
    /// </list>
    /// </summary>
    internal static class BranchSync
    {
        private static readonly AccessTools.FieldRef<UT_BranchGenerator, PcgRandom> BG_rng = SafeRef<UT_BranchGenerator, PcgRandom>("rng");
        private static readonly AccessTools.FieldRef<UT_BranchGenerator, M_GenerationBranch> BG_selected = SafeRef<UT_BranchGenerator, M_GenerationBranch>("selectedBranch");
        internal static readonly AccessTools.FieldRef<WorldLoader, WorldGenerator> WL_currentGenerator = SafeRef<WorldLoader, WorldGenerator>("currentGenerator");

        /// <summary>Generator → branch id, for branches that exist (or are being built) on this machine.</summary>
        private static readonly Dictionary<NetId, string> _branchOf = new Dictionary<NetId, string>();
        /// <summary>Client: generators this machine's player triggered while the host has not announced them yet.</summary>
        private static readonly HashSet<NetId> _pendingSwitch = new HashSet<NetId>();
        /// <summary>Client: announcements whose generator is not resolvable yet (its level still building).</summary>
        private static readonly List<(BranchCreatedMsg msg, float time)> _stash = new List<(BranchCreatedMsg, float)>();
        /// <summary>Host: the generator each branch was generated with (continuations keep using it).</summary>
        private static readonly Dictionary<BranchInfo, WorldGenerator> _generatorOf = new Dictionary<BranchInfo, WorldGenerator>();
        /// <summary>Host: generations waiting for this machine to show its world again (see HostGenerate).</summary>
        private static readonly List<(UT_BranchGenerator g, NetId id, bool local)> _hostDeferred = new List<(UT_BranchGenerator, NetId, bool)>();

        private static bool WorldShown() { var wl = WorldLoader.instance; return wl != null && wl.gameObject.activeInHierarchy; }
        public static int Created, Requests;

        private static AccessTools.FieldRef<T, F> SafeRef<T, F>(string name)
        {
            try { return AccessTools.FieldRefAccess<T, F>(name); }
            catch (Exception e) { CtLog.Warn($"[World] field {typeof(T).Name}.{name} not found: {e.Message}"); return null; }
        }

        public static void Init()
        {
            Net.On<BranchRequestMsg>(OnRequest);
            Net.On<BranchCreatedMsg>(OnCreated);
        }

        public static void Reset()
        {
            _branchOf.Clear(); _pendingSwitch.Clear(); _stash.Clear(); _generatorOf.Clear(); _hostDeferred.Clear();
            EndHold();
        }

        // ------------------------------------------------------------------ hold (teleport branches)

        private static bool _holding;
        private static Vector3 _holdPos;
        private static float _holdUntil;

        /// <summary>
        /// A generator that teleports the player into its branch (Endless Abyss start fissure) fires while the player
        /// jumps into a pit. Vanilla generates at once and locks the player while loading (CL_GameManager loading), then
        /// teleports. In a session the branch can take seconds (client request → host generation → chunk → build), and
        /// the player fell to their death meanwhile. The player is held (locked, kept at the trigger spot) until the
        /// switch teleports them, as vanilla's loading lock does.
        /// </summary>
        private static void BeginHold(UT_BranchGenerator g)
        {
            var p = ENT_Player.playerObject;
            if (g == null || !g.teleportPlayerIntoBranch || p == null || p.dead) return;
            _holdUntil = Time.realtimeSinceStartup + 90f;
            if (_holding) return;
            _holding = true;
            _holdPos = p.transform.position;
            p.Lock();
            CtLog.Info($"[World] holding the local player at {_holdPos} until branch generator {g.name} switches them");
        }

        private static void TickHold()
        {
            if (!_holding) return;
            var p = ENT_Player.playerObject;
            if (p == null || p.dead || !Net.Active || Time.realtimeSinceStartup > _holdUntil) { EndHold(); return; }
            if (!p.IsLocked()) p.Lock();
            if ((p.transform.position - _holdPos).sqrMagnitude > 1f) p.Teleport(_holdPos);
        }

        private static void EndHold()
        {
            if (!_holding) return;
            _holding = false;
            var p = ENT_Player.playerObject;
            if (p != null && !p.dead) p.UnLock();
        }

        // ------------------------------------------------------------------ trigger

        /// <summary>UT_BranchGenerator.Generate prefix. Returns false to skip the vanilla body.</summary>
        public static bool GeneratePrefix(UT_BranchGenerator g)
        {
            if (!Net.Active || g == null) return true;
            var wl = WorldLoader.instance;
            if (wl == null || g.branch == null || g.branch.Count == 0) return true;
            // A group transit (GroupTransit: Hadal Diver exit) moves every player: each machine fires the generator for
            // its own player, whoever is closest to it.
            bool group = GroupTransit.InGroupScope;
            if (group) GroupTransit.MarkGroupGenerator(g);
            bool local;
            if (group) local = true;
            else if (Interact.TriggerActor.TryGet(g.transform, out byte actor))
            {
                // A trigger zone chain (Endless Abyss start fissure: "Lost Pier Trigger"): the zone knows who walked in.
                // Zones also fire for teammates' proxies; that teammate's own machine fires the same zone for itself.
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
            if (!group && local && ENT_Player.playerObject != null && ENT_Player.playerObject.dead)
            {
                // A spectator's body follows its teammate around; it does not walk into side branches.
                CtLog.Info($"[World] ignoring branch generator {g.name}: the local player is dead (spectating)");
                return false;
            }
            if (!group && local && GroupTransit.Arriving)
            {
                // Between a group exit and the arrival the player stands at the chamber exit spot for a moment, which can
                // lie inside a just-built level of the new branch: no walk-in generator fires there.
                CtLog.Info($"[World] ignoring branch generator {g.name}: the local player is on the way into a group branch");
                return false;
            }
            // Vanilla unparents such a generator at once (DelayedBranchSwitch's first step), so destroying its parent
            // right after Generate (DEN_HadalDiver.ExitDiver) does not kill it; the prefix skips that body.
            if (g.unparentAndDestroyAfterSwitch && g.transform.parent != null) g.transform.parent = null;
            if (!StaticIds.TryGet(g, out var id))
            {
                // Not indexed (should not happen for level content). The host may still generate for itself.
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

        /// <summary>The trigger fired for whoever is closest to the generator (triggers can also see remote proxies).</summary>
        private static bool TriggeredByLocalPlayer(UT_BranchGenerator g)
        {
            var pos = (g.startTransform != null ? g.startTransform : g.transform).position;
            var me = ENT_Player.GetPlayer();
            if (me == null) return false;
            float mine = (me.transform.position - pos).sqrMagnitude;
            foreach (var p in PlayerRegistry.All)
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
            if (_branchOf.ContainsKey(m.Generator)) { CtLog.Debug($"[World] branch request for {m.Generator}: already generated"); return; }
            if (!StaticIds.TryResolve(m.Generator, out var t) || t == null) { CtLog.Warn($"[World] peer {ctx.Sender} requested a branch from unknown generator {m.Generator}"); return; }
            var g = t.GetComponent<UT_BranchGenerator>();
            if (g == null || g.branch == null || g.branch.Count == 0) { CtLog.Warn($"[World] peer {ctx.Sender} requested a branch from {m.Generator}, which is not a branch generator"); return; }
            CtLog.Info($"[World] peer {ctx.Sender} entered branch generator {g.name}: generating it");
            HostGenerate(g, m.Generator, local: false);
        }

        // ------------------------------------------------------------------ generation

        private static void HostGenerate(UT_BranchGenerator g, NetId id, bool local)
        {
            if (!WorldShown())
            {
                // GenerateBranchFromLevel runs coroutines on the WorldLoader, which HideWorld (a chamber, e.g. the Hadal Diver
                // domain) deactivated: generate once this machine shows the world again.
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
                foreach (var peer in RunLifecycle.Followers) Net.Send(msg, Target.ToPeer(peer));
            }
            Created++;
            CtLog.Info($"[World] generated branch {sel.id} from {g.name} ({(local ? "host player" : "for a client")})");
            if (local) StartSwitch(g, sel.id);
        }

        /// <summary>
        /// GenerateBranchFromLevel with the generator level's branch as current branch for the call: vanilla reads
        /// WorldLoader.currentBranch for the branch parent and (skipRegion branches) for the level list after the
        /// region, synchronously inside the first step of GenerateLevels.
        /// </summary>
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
                wl.GenerateBranchFromLevel(g.currentLevel, g.startTransform, sel, sel);
            }
            catch (Exception e) { CtLog.Error($"[World] GenerateBranchFromLevel {sel.id}", e); return false; }
            finally { wl.currentBranch = saved; }
            var bi = FindBranch(wl, sel.id);
            if (bi != null) _generatorOf[bi] = sel;
            return true;
        }

        private static void OnCreated(BranchCreatedMsg m, MessageContext ctx)
        {
            if (!Net.IsClient || !ctx.FromHost) return;
            var cfg = RunLifecycle.ClientConfig;
            if (cfg == null || m.RunId != cfg.RunId) return;
            if (!TryApplyCreated(m)) _stash.Add((m, Time.realtimeSinceStartup));
        }

        private static bool TryApplyCreated(BranchCreatedMsg m)
        {
            if (_branchOf.ContainsKey(m.Generator)) return true;
            if (!WorldShown()) return false; // hidden by a chamber: GenerateBranchFromLevel could not start its coroutines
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

        /// <summary>Per frame (module Update): retry stashed announcements.</summary>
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
            if (!WorldShown())
            {
                for (int i = 0; i < _stash.Count; i++) _stash[i] = (_stash[i].msg, Time.realtimeSinceStartup);
                return;
            }
            for (int i = _stash.Count - 1; i >= 0; i--)
            {
                var (msg, time) = _stash[i];
                if (TryApplyCreated(msg)) { _stash.RemoveAt(i); continue; }
                if (Time.realtimeSinceStartup - time > 60f)
                {
                    CtLog.Warn($"[World] dropping host branch {msg.BranchId}: generator {msg.Generator} never appeared here");
                    _stash.RemoveAt(i);
                }
            }
        }

        /// <summary>Host GenerateLevels prefix: a branch keeps the generator it was created with.</summary>
        public static void HostResolveGenerator(WorldLoader wl, BranchInfo branch, ref WorldLoader.GenerationParameters p)
        {
            if (!Net.IsHost || branch == null) return;
            if (p == null) p = new WorldLoader.GenerationParameters();
            if (p.forceResetGeneratorToGamemode) return;
            if (p.generator != null) { _generatorOf[branch] = p.generator; return; }
            if (_generatorOf.TryGetValue(branch, out var g) && g != null) p.generator = g;
            else if (branch.parentLevel == null && _generatorOf.Count > 0 && CL_GameManager.gamemode != null)
                p.generator = CL_GameManager.gamemode; // main path after a side branch was generated elsewhere
        }

        // ------------------------------------------------------------------ switching

        private static void StartSwitch(UT_BranchGenerator g, string branchId)
        {
            var wl = WorldLoader.instance;
            GroupTransit.StartRoutine(SwitchRoutine(g, branchId)); // not on WorldLoader: HideWorld (diver domain) deactivates it
        }

        /// <summary>The vanilla DelayedBranchSwitch, for the local player only, once the branch levels exist here.</summary>
        private static IEnumerator SwitchRoutine(UT_BranchGenerator g, string branchId)
        {
            if (!GroupTransit.IsGroupGenerator(g)) BeginHold(g);
            yield return new WaitForSeconds(0.3f);
            var wl = WorldLoader.instance;
            float t0 = Time.realtimeSinceStartup;
            BranchInfo b;
            while (wl == null || (b = FindBranch(wl, branchId)) == null || b.levelTracker == null || b.levelTracker.Count == 0
                   || CL_GameManager.IsLoading() || GameAccess.WorldLoaderLoading(wl) || !WorldLoader.isLoaded)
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
            bool group = GroupTransit.IsGroupGenerator(g);
            CtLog.Info($"[World] local player enters branch {branchId} (teleport={g.teleportPlayerIntoBranch}, switch={g.switchToBranchAfterGenerating}{(group ? ", group transit" : "")})");
            var first = b.levelTracker[0].GetLevel();
            if (g.teleportPlayerIntoBranch && first != null)
            {
                wl.ChangeBranch(b);
                first.SetAsCurrentLevel();
                var rot = first.GetSpawnPositionTransform().rotation;
                var pos = first.GetSpawnPosition();
                if (group) pos = GroupTransit.Spread(pos, rot);   // one spawn point for everybody: side by side
                EndHold();
                ENT_Player.playerObject.Teleport(pos, rot);
            }
            EndHold();
            if (g.switchToBranchAfterGenerating)
            {
                if (g.deleteRootBranch) wl.DeleteOtherBranches(b.id); // session-safe, see patch
                wl.ChangeBranch(b);
            }
            if (g.deleteRootLevelAfterTeleporting && g.currentLevel != null)
            {
                wl.DeleteOtherBranches();
                if (first != null) first.SetAsCurrentLevel();
                // vanilla DelayedBranchSwitch also drops the levels behind and the skyboxes (UT_Skybox) of the old path
                try { wl.UnloadPreviousLevels(); } catch (Exception e) { CtLog.Warn("[World] UnloadPreviousLevels after branch switch: " + e.Message); }
                WorldLoader.SkyboxManager.UnloadSkyboxes();
            }
            if (group) GroupTransit.OnGroupSwitched(b);
            yield return new WaitForSeconds(0.3f);
            if (g != null && g.unparentAndDestroyAfterSwitch) UnityEngine.Object.Destroy(g.gameObject);
        }

        internal static BranchInfo FindBranch(WorldLoader wl, string id)
        {
            foreach (var b in GameAccess.Branches(wl)) if (b.id == id) return b;
            return null;
        }

        // ------------------------------------------------------------------ deletion

        /// <summary>True if any player (local, remote, dead or alive) is in a level of <paramref name="b"/>.</summary>
        internal static bool Occupied(WorldLoader wl, BranchInfo b)
        {
            if (b == null) return false;
            var cur = wl.currentBranch;
            if (b == cur) return true;
            foreach (var p in PlayerRegistry.All)
            {
                if (p == null) continue;
                var li = Streaming.LevelInfoOf(p);
                if (li != null && li.branch == b) return true;
            }
            return false;
        }

        /// <summary>DeleteOtherBranches in a session: only branches nobody is in.</summary>
        public static void SafeDeleteOthers(WorldLoader wl, Func<BranchInfo, bool> keep, bool ignoreCurrentLevel)
        {
            var list = GameAccess.WL_branches != null ? GameAccess.WL_branches(wl) : null;
            if (list == null) return;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                var b = list[i];
                if (b == null || keep(b)) continue;
                if (Occupied(wl, b)) { CtLog.Info($"[World] keeping branch {b.id}: a player is in it"); continue; }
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
            BranchSync.SafeDeleteOthers(__instance, b => b.id == id, ignoreCurrentLevel: true);
            return false;
        }
    }

    /// <summary>Client → host: this client's player went through a branch generator the host has not generated yet.</summary>
    [NetMessage(MsgIds.WorldBase + 14, RateLimit = 4)]
    public struct BranchRequestMsg : INetMessage
    {
        public uint RunId; public NetId Generator;
        public void Write(BitWriter w) { w.WriteVarUInt(RunId); Generator.Write(w); }
        public void Read(BitReader r) { RunId = r.ReadVarUInt(); Generator = NetId.Read(r); }
    }

    /// <summary>Host → followers: a branch now exists (its levels follow as a chain chunk with this parent level).</summary>
    [NetMessage(MsgIds.WorldBase + 15, HostOnly = true)]
    public struct BranchCreatedMsg : INetMessage
    {
        public uint RunId; public NetId Generator; public byte Index; public string BranchId;
        public void Write(BitWriter w) { w.WriteVarUInt(RunId); Generator.Write(w); w.WriteByte(Index); w.WriteString(BranchId ?? "", 128); }
        public void Read(BitReader r) { RunId = r.ReadVarUInt(); Generator = NetId.Read(r); Index = r.ReadByte(); BranchId = r.ReadString(128); }
    }
}

namespace ClimbTogether.Game.World
{
    /// <summary>Read-only access for the Dev module.</summary>
    public static class DevWorldAccess
    {
        public static System.Collections.Generic.IEnumerable<WorldLoader.BranchInfo> Branches(WorldLoader wl) => GameAccess.Branches(wl);
    }
}
