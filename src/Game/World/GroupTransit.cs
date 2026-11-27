using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using ClimbTogether.Game.Players;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;
using BranchInfo = WorldLoader.BranchInfo;

namespace ClimbTogether.Game.World
{
    /// <summary>
    /// Group transits: one-shot forced-movement sequences that carry the player out of the level into a side branch, made
    /// to move the whole team. Today this is the Hadal Diver shortcut (Habitation → Abyss interlude
    /// <c>Campaign_Interlude_Habitation_To_Abyss_01</c> → branch <c>BR_Shortcut_HadalDiverExit</c> → Nest).
    /// <para>Vanilla sequence (level prefab + DEN_HadalDiver prefab wiring, dev action <c>diverscan</c>):</para>
    /// <list type="number">
    /// <item>Summon: the Call Platform computer unlocks the lever; lever snap point 1 → UT_Timer "Hadal Diver Summon" →
    ///   <c>HadalDiver_Root.SetActive(true)</c>. DEN_HadalDiver.Start builds the body (random segments, UnityEngine.Random),
    ///   detaches itself from the level and plays the 58 s "DEN_HadalDiver_Intro" clip (23.2 s "removepulltrigger": the
    ///   jump zone goes away; 35.2 s "noboard": music fades, branch loader disabled; 57 s DestroyDiver).</item>
    /// <item><b>Jump in</b> (stage Board): the player jumps off the platform into the run-once UT_TriggerZone
    ///   "HadalDiver_Root/Activate Pull" → <c>DEN_HadalDiver.PullPlayerToTail</c> → the tail's "hadaldiver_entrymover"
    ///   locator turns on its UT_PlayerForceMover (gravity 0, pull 6, drag 12, no distance limit), which drags
    ///   ENT_Player.GetPlayer() to "Player Mover Target"; that UT_PlayerTriggerRadius (20 m) turns the mover off, enables
    ///   the soft-parent zones (the player rides the body), removes the body blockers and activates the warp effect +
    ///   "EnterDomain" zone.</item>
    /// <item><b>Domain</b>: the ride carries the player into "EnterDomain" → UT_ChamberLoader.EnterChamber (records the
    ///   player position, spawns chamber CH_HadalSlipway, WorldLoader.HideWorld), Idle animation, SnapSegmentsToFinalPosition
    ///   (parents the player to the tail for one frame), whiteout, <c>BeginDive</c> (head segment: fissure FX + "Trigger -
    ///   Exit" zone on).</item>
    /// <item><b>Teleport</b> (stage Exit): the player climbs along the body to the head; "Trigger - Exit" turns on the head's
    ///   force mover (limit 150 m) and its "Player Mover Target" radius (50 m) → <c>UT_HadalDiverController.ExitDiver</c> →
    ///   <c>DEN_HadalDiver.ExitDiver</c>: exitEvent (whiteout, LeaveChamber = ShowWorld + teleport back to the recorded
    ///   position, UT_WorldBranchLoader.Generate + MovePlayerIntoBranch), then Destroy(diver). The generator
    ///   (teleportPlayerIntoBranch, switch, deleteRootBranch, deleteRootLevelAfterTeleporting, unparentAndDestroyAfterSwitch)
    ///   teleports the player to the first branch level's spawn (Campaign_Interlude_Diver_To_Nest_Intro_01) and deletes the
    ///   main path.</item>
    /// </list>
    /// <para>What broke in a session: every step acts on the machine's own ENT_Player only, each machine ran its own
    /// triggers, so only the jumper rode the diver; the others' copies of the diver swam on and destroyed themselves.
    /// The session's CL_GameManager.PlayerDistance (nearest living player) made the diver's player radii fire for a
    /// teammate (turning a still-flying player's mover off). The generator is a child of the diver: in a session
    /// BranchSync skipped vanilla's unparent, so ExitDiver's Destroy killed it before the switch (no teleport into the
    /// branch; clients could not resolve the host's announcement). MovePlayerIntoBranch threw on clients (branch not yet
    /// created). BranchSync only switched the player nearest to the generator.</para>
    /// <para>Now (host-authoritative, stage by stage): when the local player's vanilla trigger fires a stage, its machine
    /// reports it; the host accepts the first report of each stage from a living player and tells everybody (TransitGo).
    /// Every other machine runs the same vanilla step for its own player (earlier missing steps first): Board teleports
    /// the player into the jump zone (side by side) and invokes the zone's own chain; Domain invokes the EnterDomain
    /// chain; Exit invokes ExitDiver. The branch generator then switches every player (BranchSync group scope) and spreads
    /// them around the single spawn point. Dead players skip Board but take Domain/Exit (their spectator body and
    /// current branch follow the team); the host holds respawn assignments during the exit and then rebases dead players
    /// onto the new branch (next breakroom there). Each machine deletes the old branches once nobody is in them.</para>
    /// <para>Not grouped on purpose: walk-in shortcuts (Tangled Sink, Expulsion Chute, Rotten Duct, Body Cavity, ladder
    /// realm, Lost Pier fissure, Nest sub-region generators) stay per player: they are permanent openings every player
    /// can take (or not) by themselves, and BranchSync keeps both paths alive while somebody is on each.</para>
    /// </summary>
    internal static class GroupTransit
    {
        internal const byte Board = 1, Domain = 2, Exit = 3;
        private static readonly string[] StageNames = { "-", "board", "domain", "exit" };

        private static readonly AccessTools.FieldRef<UT_TriggerZone, bool> Z_hasRun = AccessTools.FieldRefAccess<UT_TriggerZone, bool>("hasRun");
        private static readonly AccessTools.FieldRef<UT_PlayerTriggerRadius, bool> R_hasRun = AccessTools.FieldRefAccess<UT_PlayerTriggerRadius, bool>("hasRun");
        private static readonly AccessTools.FieldRef<UT_PlayerTriggerRadius, bool> R_inside = AccessTools.FieldRefAccess<UT_PlayerTriggerRadius, bool>("isInside");
        private static readonly AccessTools.FieldRef<UT_ChamberLoader, M_Chamber> CL_spawned = AccessTools.FieldRefAccess<UT_ChamberLoader, M_Chamber>("spawnedChamber");

        /// <summary>Highest stage the local player has done per transit anchor (static id of the DEN_HadalDiver).</summary>
        private static readonly Dictionary<NetId, byte> _local = new Dictionary<NetId, byte>();
        /// <summary>Host: highest stage announced per anchor.</summary>
        private static readonly Dictionary<NetId, byte> _fired = new Dictionary<NetId, byte>();
        private static readonly Dictionary<NetId, UT_BranchGenerator> _genOf = new Dictionary<NetId, UT_BranchGenerator>();
        private static readonly HashSet<UT_BranchGenerator> _groupGens = new HashSet<UT_BranchGenerator>();
        private static readonly Dictionary<int, bool> _localRadius = new Dictionary<int, bool>();
        private static readonly List<(NetId anchor, byte stage, byte initiator, DiverClock clock)> _queue = new List<(NetId, byte, byte, DiverClock)>();
        private static int _forcing, _groupScope;
        private static float _holdUntil = -1f;
        private static BranchInfo _lastGroupBranch;
        private static readonly HashSet<string> _cleaning = new HashSet<string>();
        public static int Reports, Gos, Forced, Rebased, Deleted;
        private static string _last = "";

        public static bool InGroupScope => _groupScope > 0;
        public static bool Forcing => _forcing > 0;
        /// <summary>The local player left the diver and waits for the group branch switch (see BranchSync.GeneratePrefix).</summary>
        public static bool Arriving => Time.unscaledTime < _arrivingUntil;
        private static float _arrivingUntil = -1f;

        /// <summary>Coroutines on CL_GameManager, never on WorldLoader: HideWorld (chamber) deactivates World_Root.</summary>
        internal static void StartRoutine(IEnumerator r)
        {
            var gm = CL_GameManager.gMan;
            if (gm != null && gm.isActiveAndEnabled) gm.StartCoroutine(r);
            else if (Plugin.Instance != null) Plugin.Instance.StartCoroutine(r);
        }

        public static void Init()
        {
            Net.On<TransitReportMsg>(OnReport);
            Net.On<TransitGoMsg>(OnGo);
            Net.On<TransitRebaseMsg>(OnRebase);
            DeathFlow.HoldAssignments = () => Net.IsHost && Time.unscaledTime < _holdUntil;
        }

        public static void Reset()
        {
            _local.Clear(); _fired.Clear(); _genOf.Clear(); _groupGens.Clear(); _localRadius.Clear(); _queue.Clear();
            _forcing = 0; _groupScope = 0; _holdUntil = -1f; _arrivingUntil = -1f; _lastGroupBranch = null; _cleaning.Clear();
        }

        private static uint RunId => Net.IsHost ? RunLifecycle.RunId : (RunLifecycle.ClientConfig?.RunId ?? 0);
        private static string Name(byte s) => s < StageNames.Length ? StageNames[s] : s.ToString();
        private static byte LocalStage(NetId a) => _local.TryGetValue(a, out var s) ? s : (byte)0;
        private static bool LocalAlive()
        {
            var me = ENT_Player.GetPlayer();
            return me != null && !me.dead && !DeathFlow.LocalDead;
        }

        // ================================================================== vanilla hooks (patches)

        /// <summary>DEN_HadalDiver.Start postfix: remember the branch generator and detach it (see class doc).</summary>
        public static void OnDiverStart(DEN_HadalDiver d)
        {
            if (!Net.Active || d == null) return;
            var g = GeneratorOf(d);
            if (g != null && StaticIds.TryGet(d.transform, out var id)) _genOf[id] = g;
            if (g != null && g.unparentAndDestroyAfterSwitch && g.transform.parent != null) g.transform.parent = null;
            CtLog.Info($"[Transit] hadal diver {(StaticIds.TryGet(d.transform, out var a) ? a.ToString() : "(no id)")} started here ({d.segments?.Count ?? 0} segments, generator {(g != null ? g.name : "none")})");
        }

        /// <summary>Seed for the diver body (vanilla picks segments with UnityEngine.Random): same body on every machine.</summary>
        public static bool TrySeed(DEN_HadalDiver d, out int seed)
        {
            seed = 0;
            if (!Net.Active || d == null || !StaticIds.TryGet(d.transform, out var id)) return false;
            seed = (int)(id.Value * 2654435761u ^ RunId * 40503u);
            return true;
        }

        /// <summary>The local player's own vanilla trigger ran a stage (not one we forced).</summary>
        public static void OnLocalStage(DEN_HadalDiver d, byte stage)
        {
            if (!Net.Active || d == null || Forcing) return;
            if (!StaticIds.TryGet(d.transform, out var id)) { CtLog.Warn($"[Transit] hadal diver {d.name} has no static id; stage {Name(stage)} stays local"); return; }
            if (LocalStage(id) < stage) _local[id] = stage;
            if (!LocalAlive()) return;
            Reports++;
            _last = $"local {Name(stage)}";
            CtLog.Info($"[Transit] local player {Name(stage)} on diver {id}");
            var clock = DiverClock.Of(d);
            if (Net.IsHost) HostFire(id, stage, Net.LocalPeer, clock);
            else Net.Send(new TransitReportMsg { RunId = RunId, Anchor = id, Stage = stage, Clock = clock }, Target.Host);
        }

        /// <summary>DEN_HadalDiver.ExitDiver prefix (session). Returns false to skip the vanilla body.</summary>
        public static bool ExitPrefix(DEN_HadalDiver d)
        {
            _arrivingUntil = Time.unscaledTime + 30f;
            OnLocalStage(d, Exit);
            if (StaticIds.TryGet(d.transform, out var id) && LocalStage(id) < Exit) _local[id] = Exit;
            var g = GeneratorOf(d);
            if (g != null && g.unparentAndDestroyAfterSwitch && g.transform.parent != null) g.transform.parent = null;
            var loader = d.GetComponent<UT_ChamberLoader>();
            if (loader != null && CL_spawned != null && CL_spawned(loader) != null) return true; // vanilla (scoped by the caller)
            // Never entered the domain here: LeaveChamber would throw before the generator runs. Same outcome without it.
            CtLog.Info("[Transit] exit without the domain chamber here: generating directly");
            if (g != null) g.Generate();
            d.DestroyDiver();
            return false;
        }

        public static void EnterGroupScope() => _groupScope++;
        public static void ExitGroupScope() { if (_groupScope > 0) _groupScope--; }
        public static void MarkGroupGenerator(UT_BranchGenerator g) { if (g != null) _groupGens.Add(g); }
        public static bool IsGroupGenerator(UT_BranchGenerator g) => g != null && _groupGens.Contains(g);

        /// <summary>Player radii on the diver act on the local player only (the session's PlayerDistance is "any player").</summary>
        public static bool IsLocalOnlyRadius(UT_PlayerTriggerRadius pr)
        {
            if (pr == null) return false;
            int key = pr.GetInstanceID();
            if (!_localRadius.TryGetValue(key, out var v))
                _localRadius[key] = v = pr.GetComponentInParent<DEN_HadalDiver>(true) != null;
            return v;
        }

        /// <summary>Vanilla UT_PlayerTriggerRadius.FixedUpdate against the local (living) player only.</summary>
        public static void LocalRadiusTick(UT_PlayerTriggerRadius pr)
        {
            if (pr.runOnce && R_hasRun(pr)) return;
            var me = ENT_Player.GetPlayer();
            if (CL_GameManager.gMan == null || me == null) return;
            float d = LocalAlive() ? Vector3.Distance(me.transform.position, pr.transform.position) : float.PositiveInfinity;
            if (d > pr.playerVicinity)
            {
                if (R_inside(pr)) { R_inside(pr) = false; pr.exitEvent.Invoke(); }
            }
            else if (!R_inside(pr))
            {
                R_inside(pr) = true;
                R_hasRun(pr) = true;
                pr.enterEvent.Invoke();
            }
        }

        // ================================================================== host

        private static void OnReport(TransitReportMsg m, MessageContext ctx)
        {
            if (!Net.IsHost || ctx.IsLocal || m.RunId != RunLifecycle.RunId || !RunLifecycle.Followers.Contains(ctx.Sender)) return;
            if (m.Stage < Board || m.Stage > Exit) return;
            if (!StaticIds.TryResolve(m.Anchor, out var t) || t == null || t.GetComponent<DEN_HadalDiver>() == null)
            { CtLog.Warn($"[Transit] peer {ctx.Sender} reported {Name(m.Stage)} on unknown diver {m.Anchor}"); return; }
            var p = PlayerRegistry.Get(ctx.Sender);
            if (p == null || !p.Alive) { CtLog.Info($"[Transit] ignoring {Name(m.Stage)} from peer {ctx.Sender}: not alive"); return; }
            Reports++;
            HostFire(m.Anchor, m.Stage, ctx.Sender, m.Clock);
        }

        private static void HostFire(NetId anchor, byte stage, byte initiator, DiverClock clock)
        {
            if (_fired.TryGetValue(anchor, out var f) && f >= stage) return;
            _fired[anchor] = stage;
            Gos++;
            CtLog.Info($"[Transit] peer {initiator} did {Name(stage)} on diver {anchor}: every player follows");
            var msg = new TransitGoMsg { RunId = RunLifecycle.RunId, Anchor = anchor, Stage = stage, Initiator = initiator, Clock = clock };
            foreach (var peer in RunLifecycle.Followers) Net.Send(msg, Target.ToPeer(peer));
            _queue.Add((anchor, stage, initiator, clock));
            if (stage == Exit)
            {
                _holdUntil = Time.unscaledTime + 60f;
                var wl = WorldLoader.instance;
                StartRoutine(HostAfterExit());
            }
        }

        /// <summary>Host: once the team is in the new branch, dead players respawn there (next breakroom of that branch).</summary>
        private static IEnumerator HostAfterExit()
        {
            float t0 = Time.unscaledTime;
            while (_lastGroupBranch == null && Time.unscaledTime - t0 < 45f) yield return new WaitForSecondsRealtime(0.5f);
            var b = _lastGroupBranch;
            var wl = WorldLoader.instance;
            // wait (bounded) until the old branches are gone, so no breakroom of the abandoned path can be picked
            while (b != null && wl != null && OtherBranches(wl, b) > 0 && Time.unscaledTime - t0 < 45f) yield return new WaitForSecondsRealtime(0.5f);
            _holdUntil = -1f;
            if (b == null || wl == null || b.levelTracker == null || b.levelTracker.Count == 0) { CtLog.Warn("[Transit] host never entered the group branch; respawns unchanged"); yield break; }
            ushort baseLevel = LevelChain.NetLevelOf(b.levelTracker[0]);
            var changed = DeathFlow.RebaseDead(lvl => InBranch(lvl, b), baseLevel);
            Rebased += changed.Count;
            if (changed.Count > 0) CtLog.Info($"[Transit] dead players {string.Join(",", changed)} now respawn in branch {b.id} (after level {baseLevel})");
            var msg = new TransitRebaseMsg { RunId = RunLifecycle.RunId, BaseLevel = baseLevel };
            foreach (var peer in changed) if (peer != Net.LocalPeer) Net.Send(msg, Target.ToPeer(peer));
            if (changed.Contains(Net.LocalPeer)) DeathFlow.CancelPending(lvl => InBranch(lvl, b));
        }

        // ================================================================== everybody

        private static void OnGo(TransitGoMsg m, MessageContext ctx)
        {
            if (!Net.IsClient || !ctx.FromHost || m.RunId != RunId) return;
            Gos++;
            _queue.Add((m.Anchor, m.Stage, m.Initiator, m.Clock));
        }

        private static void OnRebase(TransitRebaseMsg m, MessageContext ctx)
        {
            if (!Net.IsClient || !ctx.FromHost || m.RunId != RunId) return;
            BranchInfo b = null;
            var wl = WorldLoader.instance;
            if (wl != null && LevelChain.TryGetLevel(m.BaseLevel, out var lvl)) b = LevelChain.FindLevelInfo(wl, lvl)?.branch;
            if (b == null) { DeathFlow.CancelPending(null); return; }
            DeathFlow.CancelPending(l => InBranch(l, b));
        }

        /// <summary>Per frame (module Update): run the stages the host announced for the local player.</summary>
        public static void Update()
        {
            if (!Net.Active || _queue.Count == 0) return;
            var wl = WorldLoader.instance;
            if (wl == null || ENT_Player.GetPlayer() == null) return;
            var items = _queue.ToArray();
            _queue.Clear();
            foreach (var (anchor, stage, initiator, clock) in items)
            {
                _last = $"go {Name(stage)} by #{initiator}";
                if (stage == Exit && !LocalAlive()) DeathFlow.CancelPending(null); // the breakroom was on the old path
                if (LocalStage(anchor) >= stage) { CtLog.Debug($"[Transit] {Name(stage)} already done here"); continue; }
                StartRoutine(Force(anchor, stage, initiator, clock));
            }
        }

        private static IEnumerator Force(NetId anchor, byte stage, byte initiator, DiverClock clock)
        {
            byte done = LocalStage(anchor);
            bool alive = LocalAlive();
            if (!alive && stage == Board) { CtLog.Info("[Transit] board: local player is dead, not jumping in"); yield break; }
            _local[anchor] = stage; // claim: a vanilla trigger during this routine must not report the stage again
            var me = ENT_Player.GetPlayer();
            DEN_HadalDiver d = null;
            if (StaticIds.TryResolve(anchor, out var t) && t != null) d = t.GetComponent<DEN_HadalDiver>();
            Forced++;
            CtLog.Info($"[Transit] following #{initiator}: {Name(stage)} for the local player ({(alive ? "alive" : "dead")}, done={Name(done)}, diver {(d == null ? "gone" : d.gameObject.activeInHierarchy ? "active" : "inactive")})");

            if (d != null && !d.gameObject.activeInHierarchy && stage < Exit)
            {
                // The summon did not run on this machine: summon it now (vanilla HadalDiver_Root.SetActive(true)).
                for (var x = d.transform; x != null && x.GetComponent<M_Level>() == null; x = x.parent)
                    if (!x.gameObject.activeSelf) x.gameObject.SetActive(true);
                for (int i = 0; i < 3; i++) yield return null;
            }

            if (stage == Exit)
            {
                if (d != null)
                {
                    using (ForceScope.Begin()) d.ExitDiver();   // patched: group scope + chamber check
                }
                else if (_genOf.TryGetValue(anchor, out var g) && g != null)
                {
                    EnterGroupScope();
                    try { g.Generate(); } finally { ExitGroupScope(); }
                }
                else CtLog.Warn($"[Transit] exit: diver {anchor} and its generator are gone here; nothing to switch");
                yield break;
            }
            if (d == null || me == null) { CtLog.Warn($"[Transit] {Name(stage)}: diver {anchor} is not here"); yield break; }

            if (alive && done < Board)
            {
                // The jump only works while the body passes the platform: run this diver at the jumper's clock first.
                if (stage == Board) clock.Apply(d);
                RunBoard(anchor, d, me);
                yield return null;
                yield return null;
            }
            if (stage < Domain) yield break;
            if (alive) RunDomain(d, me);
            else
            {
                // A spectator does not enter the chamber (it hides the world, and the host would stop generating): the
                // diver only stops its intro swim (which ends in DestroyDiver) so the team rides a diver everybody sees.
                var anim = d.GetComponent<UT_SimpleAnimatorController>();
                if (anim != null) anim.SetAnimatorBool("Idle:true");
                CtLog.Info("[Transit] domain: local player is dead; diver set to idle here");
            }
        }

        private static void RunBoard(NetId anchor, DEN_HadalDiver d, ENT_Player me)
        {
            Transform level = LevelSpace.TryGetLevel(anchor.LevelInstance, out var lt) ? lt : null;
            var zone = FindZone(level, nameof(DEN_HadalDiver.PullPlayerToTail)) ?? FindZone(d.transform, nameof(DEN_HadalDiver.PullPlayerToTail));
            if (zone == null) { CtLog.Warn("[Transit] board: no jump zone (PullPlayerToTail) found"); return; }
            Z_hasRun(zone) = true;
            var bc = zone.GetComponent<BoxCollider>();
            var center = bc != null ? zone.transform.TransformPoint(bc.center) : zone.transform.position;
            var pos = Spread(center, zone.transform.rotation);
            me.Teleport(pos);
            using (ForceScope.Begin()) zone.onEnter.Invoke(me.transform);
            CtLog.Info($"[Transit] local player jumped in (forced) at {pos}");
        }

        private static void RunDomain(DEN_HadalDiver d, ENT_Player me)
        {
            Transform level = null;
            if (StaticIds.TryGet(d.transform, out var id)) LevelSpace.TryGetLevel(id.LevelInstance, out level);
            var zone = FindZone(d.transform, nameof(DEN_HadalDiver.BeginDive)) ?? FindZone(level, nameof(DEN_HadalDiver.BeginDive));
            if (zone == null) { CtLog.Warn("[Transit] domain: no EnterDomain zone (BeginDive) found"); return; }
            Z_hasRun(zone) = true;
            using (ForceScope.Begin()) zone.onEnter.Invoke(me.transform);
            CtLog.Info($"[Transit] local player entered the diver domain (forced) via '{zone.name}'");
        }

        private sealed class ForceScope : IDisposable
        {
            public static ForceScope Begin() { _forcing++; return new ForceScope(); }
            public void Dispose() { if (_forcing > 0) _forcing--; }
        }

        // ================================================================== after the switch

        /// <summary>BranchSync: this machine's player just switched into a group branch.</summary>
        public static void OnGroupSwitched(BranchInfo b)
        {
            if (b == null) return;
            _arrivingUntil = Time.unscaledTime + 5f; // teammates (and a spectator body following them) still arriving
            _lastGroupBranch = b;
            var wl = WorldLoader.instance;
            if (_cleaning.Add(b.id)) StartRoutine(Cleanup(b));
        }

        /// <summary>
        /// Vanilla deletes the main path right after its player switched; in a session BranchSync keeps a branch while
        /// anybody is in it, and the team arrives over a second or two. Retry until the old branches are empty, then delete.
        /// </summary>
        private static IEnumerator Cleanup(BranchInfo b)
        {
            float t0 = Time.unscaledTime;
            while (Time.unscaledTime - t0 < 120f && Net.Active)
            {
                yield return new WaitForSecondsRealtime(1f);
                var wl = WorldLoader.instance;
                if (wl == null) yield break;
                int others = OtherBranches(wl, b), free = 0;
                if (others == 0) break;
                foreach (var o in GameAccess.Branches(wl)) if (o != b && !BranchSync.Occupied(wl, o)) free++;
                if (free == 0) continue;
                int before = others;
                wl.DeleteOtherBranches(b.id); // session-safe (BranchSync): only branches nobody is in
                Deleted += before - OtherBranches(wl, b);
            }
            CtLog.Info($"[Transit] old branches after the group switch into {b.id}: {OtherBranches(WorldLoader.instance, b)} left");
        }

        private static int OtherBranches(WorldLoader wl, BranchInfo b)
        {
            int n = 0;
            if (wl == null) return 0;
            foreach (var o in GameAccess.Branches(wl)) if (o != null && o != b) n++;
            return n;
        }

        private static bool InBranch(ushort level, BranchInfo b)
        {
            var wl = WorldLoader.instance;
            return wl != null && LevelChain.TryGetLevel(level, out var lvl) && LevelChain.FindLevelInfo(wl, lvl)?.branch == b;
        }

        /// <summary>Several players arriving at one spawn point: side by side (free spots only), host in the middle.</summary>
        public static Vector3 Spread(Vector3 pos, Quaternion rot)
        {
            int slot = 0;
            foreach (var p in PlayerRegistry.All) if (p != null && p.Peer < Net.LocalPeer) slot++;
            if (slot == 0) return pos;
            Vector3 right = rot * Vector3.right, back = rot * Vector3.back;
            Vector3[] offs = { right, -right, back, right + back, -right + back };
            var me = ENT_Player.GetPlayer();
            int mask = Physics.DefaultRaycastLayers;
            if (me != null) mask &= ~(1 << me.gameObject.layer);
            for (int k = 0; k < offs.Length; k++)
            {
                var o = offs[(slot - 1 + k) % offs.Length] * 0.9f;
                var c = pos + o;
                if (Physics.CheckCapsule(c + Vector3.up * 0.45f, c + Vector3.up * 1.5f, 0.3f, mask, QueryTriggerInteraction.Ignore)) continue;
                if (Physics.Linecast(pos + Vector3.up, c + Vector3.up, mask, QueryTriggerInteraction.Ignore)) continue;
                return c;
            }
            return pos;
        }

        // ================================================================== lookup

        private static UT_BranchGenerator GeneratorOf(DEN_HadalDiver d)
        {
            if (d == null) return null;
            if (StaticIds.TryGet(d.transform, out var id) && _genOf.TryGetValue(id, out var cached) && cached != null) return cached;
            var ev = d.exitEvent;
            if (ev != null)
                for (int i = 0; i < ev.GetPersistentEventCount(); i++)
                    if (ev.GetPersistentTarget(i) is UT_BranchGenerator g) return g;
            return d.GetComponentInChildren<UT_BranchGenerator>(true);
        }

        /// <summary>A trigger zone under <paramref name="root"/> whose onEnter calls <paramref name="method"/> (active ones first).</summary>
        private static UT_TriggerZone FindZone(Transform root, string method)
        {
            if (root == null) return null;
            UT_TriggerZone any = null;
            foreach (var z in root.GetComponentsInChildren<UT_TriggerZone>(true))
            {
                if (z == null || z.onEnter == null) continue;
                for (int i = 0; i < z.onEnter.GetPersistentEventCount(); i++)
                {
                    if (z.onEnter.GetPersistentMethodName(i) != method) continue;
                    if (z.gameObject.activeInHierarchy) return z;
                    if (any == null) any = z;
                }
            }
            return any;
        }

        // ================================================================== dev

        public static string Describe()
        {
            var sb = new StringBuilder();
            var d = DEN_HadalDiver.instance;
            sb.Append($"diver={(d == null ? "none" : (d.gameObject.activeInHierarchy ? "active" : "inactive"))}");
            if (d != null && StaticIds.TryGet(d.transform, out var id))
            {
                var loader = d.GetComponent<UT_ChamberLoader>();
                sb.Append($" {id} local={Name(LocalStage(id))} fired={(_fired.TryGetValue(id, out var f) ? Name(f) : "-")} chamber={(loader != null && CL_spawned(loader) != null)}");
                var me = ENT_Player.GetPlayer();
                foreach (var r in d.GetComponentsInChildren<UT_PlayerTriggerRadius>(true))
                {
                    var mover = r.GetComponentInParent<UT_PlayerForceMover>();
                    string role = null;
                    for (int i = 0; i < r.enterEvent.GetPersistentEventCount(); i++)
                    {
                        var mn = r.enterEvent.GetPersistentMethodName(i);
                        if (mn == nameof(UT_HadalDiverController.ToggleSoftParentZones)) role = "tail";
                        else if (mn == nameof(UT_HadalDiverController.ExitDiver)) role = "head";
                    }
                    if (role == null) continue;
                    sb.Append($" {role}@{LevelSpace.ToLocal(r.transform.position, out var rl)}:{rl} d={(me != null ? Vector3.Distance(me.transform.position, r.transform.position) : -1f):F0} mover={(mover != null && mover.active)}{(mover != null && mover.resetFallingDistance ? "(resetfall)" : "")} ran={R_hasRun(r)} act={r.gameObject.activeInHierarchy}");
                }
            }
            var wl = WorldLoader.instance;
            sb.Append($" branch={(wl?.currentBranch?.id ?? "-")} branches={(wl != null ? OtherBranches(wl, null) : 0)} reports={Reports} gos={Gos} forced={Forced} rebased={Rebased} deleted={Deleted} last='{_last}'");
            return sb.ToString();
        }

        /// <summary>Dev: summon the diver here (what the lever's timer does).</summary>
        public static string DevSummon()
        {
            foreach (var d in Resources.FindObjectsOfTypeAll<DEN_HadalDiver>())
            {
                if (d == null || !d.gameObject.scene.IsValid()) continue;
                for (var x = d.transform; x != null && x.GetComponent<M_Level>() == null; x = x.parent)
                    if (!x.gameObject.activeSelf) x.gameObject.SetActive(true);
                return $"summoned diver in level {LevelSpace.LevelOf(d.transform)}";
            }
            return "no hadal diver loaded";
        }

        /// <summary>Dev: the local player jumps into the pull zone (the vanilla trigger fires by physics).</summary>
        public static string DevBoard(ENT_Player me)
        {
            var d = DEN_HadalDiver.instance;
            if (d == null || me == null) return "no active diver";
            LevelSpace.TryGetLevel(LevelSpace.LevelOf(d.transform), out var level);
            if (level == null && StaticIds.TryGet(d.transform, out var id)) LevelSpace.TryGetLevel(id.LevelInstance, out level);
            var zone = FindZone(level, nameof(DEN_HadalDiver.PullPlayerToTail));
            if (zone == null) return "no jump zone";
            var bc = zone.GetComponent<BoxCollider>();
            var c = bc != null ? zone.transform.TransformPoint(bc.center) : zone.transform.position;
            me.Teleport(c + Vector3.up * 3f);
            return $"dropping into '{zone.name}' at {c} (active={zone.gameObject.activeInHierarchy})";
        }

        /// <summary>Dev: run the EnterDomain chain as the local player's own trigger would (reported, not forced).</summary>
        public static string DevDomain(ENT_Player me)
        {
            var d = DEN_HadalDiver.instance;
            if (d == null || me == null) return "no active diver";
            var zone = FindZone(d.transform, nameof(DEN_HadalDiver.BeginDive));
            if (zone == null) return "no EnterDomain zone";
            Z_hasRun(zone) = true;
            zone.onEnter.Invoke(me.transform);
            return $"entered the domain via '{zone.name}'";
        }

        /// <summary>Dev: climb to the head's teleport trigger: "Trigger - Exit" chain, then stand on the head target radius.</summary>
        public static string DevExit(ENT_Player me)
        {
            var d = DEN_HadalDiver.instance;
            if (d == null || me == null) return "no active diver";
            var zone = FindZone(d.transform, "FadeTo");
            if (zone == null) return "no head exit zone (BeginDive first)";
            Z_hasRun(zone) = true;
            zone.onEnter.Invoke(me.transform);
            UT_PlayerTriggerRadius target = null;
            foreach (var r in zone.transform.parent.GetComponentsInChildren<UT_PlayerTriggerRadius>(true))
                for (int i = 0; i < r.enterEvent.GetPersistentEventCount(); i++)
                    if (r.enterEvent.GetPersistentMethodName(i) == nameof(UT_HadalDiverController.ExitDiver)) target = r;
            if (target == null) return "no head teleport radius";
            me.Teleport(target.transform.position + Vector3.up * 0.5f);
            return $"at the head teleport trigger '{target.name}' (active={target.gameObject.activeInHierarchy}) {target.transform.position}";
        }
    }

    /// <summary>
    /// Where the diver's animation (the 58 s intro swim) was when a stage happened, in session time. Each machine plays
    /// its own copy from its own summon; a forced jump-in runs at the jumper's clock so the pull reaches the body.
    /// </summary>
    public struct DiverClock
    {
        public int StateHash; public float StateTime; public double At;

        public static DiverClock Of(DEN_HadalDiver d)
        {
            var c = new DiverClock { At = Net.Time };
            var an = d != null ? d.GetComponent<Animator>() : null;
            if (an == null || !an.isActiveAndEnabled) return c;
            var st = an.GetCurrentAnimatorStateInfo(0);
            c.StateHash = st.fullPathHash;
            c.StateTime = st.normalizedTime * st.length;
            return c;
        }

        public void Apply(DEN_HadalDiver d)
        {
            var an = d != null ? d.GetComponent<Animator>() : null;
            if (StateHash == 0 || an == null || !an.isActiveAndEnabled || float.IsNaN(StateTime) || float.IsInfinity(StateTime) || double.IsNaN(At)) return;
            var st = an.GetCurrentAnimatorStateInfo(0);
            if (st.fullPathHash != StateHash || st.length <= 0f) return;
            float target = StateTime + (float)Math.Max(0, Math.Min(2.0, Net.Time - At));
            float mine = st.normalizedTime * st.length;
            if (Mathf.Abs(target - mine) < 1f) return; // summons via the replicated lever differ by the latency only
            an.Play(StateHash, 0, target / st.length);
            an.Update(0f);
            SnapBody(d);
            CtLog.Info($"[Transit] diver clock {mine:F1}s -> {target:F1}s (jumper's)");
        }

        private static readonly AccessTools.FieldRef<DEN_HadalDiver, List<Quaternion>> D_targetRotation = AccessTools.FieldRefAccess<DEN_HadalDiver, List<Quaternion>>("targetRotation");
        private static readonly System.Reflection.MethodInfo D_Movement = AccessTools.Method(typeof(DEN_HadalDiver), "Movement");

        /// <summary>The body chases its target with a lerp: after a clock jump put it straight on the new pose (as Start does).</summary>
        private static void SnapBody(DEN_HadalDiver d)
        {
            try
            {
                if (d.segments == null || d.segments.Count == 0 || d.targetTransform == null) return;
                d.segments[0].transform.SetPositionAndRotation(d.targetTransform.position, d.targetTransform.rotation);
                var tr = D_targetRotation(d);
                if (tr != null && tr.Count > 0)
                {
                    tr[0] = Quaternion.Euler(d.pitchTarget, d.yawTarget, d.rollTarget) * d.targetTransform.localRotation;
                    for (int j = 1; j < tr.Count; j++) tr[j] = tr[j - 1];
                }
                D_Movement?.Invoke(d, null);
            }
            catch (Exception e) { CtLog.Warn("[Transit] diver body snap: " + e.Message); }
        }

        public void Write(BitWriter w) { w.WriteInt(StateHash); w.WriteFloat(StateTime); w.WriteDouble(At); }
        public static DiverClock Read(BitReader r) => new DiverClock { StateHash = r.ReadInt(), StateTime = r.ReadFloat(), At = r.ReadDouble() };
    }

    public sealed class GroupTransitModule : CtModule
    {
        public override string Name => "GroupTransit";
        public override int Order => 6;
        public override void Init() => GroupTransit.Init();
        public override void Update() => GroupTransit.Update();
        public override void OnSceneLoaded(string sceneName) => GroupTransit.Reset();
        public override void OnSessionEnded(string reason) => GroupTransit.Reset();
    }

    /// <summary>Client → host: this client's own vanilla trigger ran a transit stage.</summary>
    [NetMessage(MsgIds.WorldBase + 22, RateLimit = 8)]
    public struct TransitReportMsg : INetMessage
    {
        public uint RunId; public NetId Anchor; public byte Stage; public DiverClock Clock;
        public void Write(BitWriter w) { w.WriteVarUInt(RunId); Anchor.Write(w); w.WriteByte(Stage); Clock.Write(w); }
        public void Read(BitReader r) { RunId = r.ReadVarUInt(); Anchor = NetId.Read(r); Stage = r.ReadByte(); Clock = DiverClock.Read(r); }
    }

    /// <summary>Host → followers: a living player did this stage; every machine runs it for its own player.</summary>
    [NetMessage(MsgIds.WorldBase + 23, HostOnly = true)]
    public struct TransitGoMsg : INetMessage
    {
        public uint RunId; public NetId Anchor; public byte Stage; public byte Initiator; public DiverClock Clock;
        public void Write(BitWriter w) { w.WriteVarUInt(RunId); Anchor.Write(w); w.WriteByte(Stage); w.WriteByte(Initiator); Clock.Write(w); }
        public void Read(BitReader r) { RunId = r.ReadVarUInt(); Anchor = NetId.Read(r); Stage = r.ReadByte(); Initiator = r.ReadByte(); Clock = DiverClock.Read(r); }
    }

    /// <summary>Host → a dead peer: the team moved into the branch of BaseLevel; drop a pending respawn outside it.</summary>
    [NetMessage(MsgIds.WorldBase + 24, HostOnly = true)]
    public struct TransitRebaseMsg : INetMessage
    {
        public uint RunId; public ushort BaseLevel;
        public void Write(BitWriter w) { w.WriteVarUInt(RunId); w.WriteVarUInt(BaseLevel); }
        public void Read(BitReader r) { RunId = r.ReadVarUInt(); BaseLevel = (ushort)r.ReadVarUInt(); }
    }
}
