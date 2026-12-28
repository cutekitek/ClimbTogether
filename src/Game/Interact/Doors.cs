using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using ClimbTogether.Game.Players;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Events;

namespace ClimbTogether.Game.Interact
{
    public static class Doors
    {
        public const float PassedAboveMeters = 20f;

        internal static readonly AccessTools.FieldRef<UT_TriggerZone, bool> ZoneHasRunExit = AccessTools.FieldRefAccess<UT_TriggerZone, bool>("hasRunExit");

        private sealed class Zone
        {
            public NetId Id;
            public ushort Level;
            public UT_TriggerZone Trigger;
            public UT_PlayerTriggerRadius Radius;
            public Collider Col;
            public bool GateEnter, GateExit;
            public bool FiredEnter, FiredExit;
            public int EnterFires, ExitFires;
            public bool ExitArmed;
            public List<UT_BranchGenerator> Generators;
            public List<CloseTarget> Closes;
            public string HeldText;
            public float NextImplausibleLog;
            public readonly HashSet<byte> Generated = new HashSet<byte>();
            public readonly HashSet<byte> Entered = new HashSet<byte>();
            public readonly HashSet<byte> Inside = new HashSet<byte>();
            public readonly HashSet<byte> WasInside = new HashSet<byte>();

            public Bounds Bounds => Col != null ? Col.bounds : new Bounds(Center, Vector3.one * 2f * (Radius != null ? Radius.playerVicinity : 0f));
            public bool RunOnce => Trigger != null ? Trigger.runOnce : Radius != null && Radius.runOnce;
            public Vector3 Center => Col != null ? Col.bounds.center : (Trigger != null ? Trigger.transform.position : Radius != null ? Radius.transform.position : Vector3.zero);
            public float Top => Col != null ? Col.bounds.max.y : Center.y + (Radius != null ? Radius.playerVicinity : 0f);
        }

        private static readonly Dictionary<int, Zone> _byInstance = new Dictionary<int, Zone>();
        private static readonly Dictionary<NetId, Zone> _byId = new Dictionary<NetId, Zone>();
        private static float _nextTick;
        private static readonly Dictionary<byte, bool> _wasAlive = new Dictionary<byte, bool>();
        private static readonly Dictionary<byte, float> _arrivedAt = new Dictionary<byte, float>();
        public const float ArrivalWindow = 8f;
        [ThreadStatic] private static int _init;

        internal static bool IsGated(Component c) => c != null && _byInstance.ContainsKey(c.GetInstanceID());
        public static int Reports, Fired, Replayed, OpenRequests, OpensGranted, ClosesBlocked, CyclingIgnored;
        private static readonly Dictionary<NetId, (float since, int count, float muteUntil)> _requestRate = new Dictionary<NetId, (float, int, float)>();

        public static void Init()
        {
            Net.On<ZoneReport>(OnReport);
            Net.On<ZoneFired>(OnFired);
            Net.On<DoorRequest>(OnDoorRequest);
        }

        public static void Reset() { _byInstance.Clear(); _byId.Clear(); _wasAlive.Clear(); _arrivedAt.Clear(); _requestRate.Clear(); }

        public static void OnPeerLeft(byte peer)
        {
            _wasAlive.Remove(peer); _arrivedAt.Remove(peer);
            foreach (var z in _byId.Values) { z.Entered.Remove(peer); z.Inside.Remove(peer); z.WasInside.Remove(peer); z.Generated.Remove(peer); }
        }


        public static void OnLevelIndexed(ushort level, Transform root)
        {
            if (!Net.Active || root == null) return;
            foreach (var d in root.GetComponentsInChildren<UT_Door>(true))
            {
                if (d == null || !StaticIds.TryGet(d.transform, out var id) || !id.IsStatic) continue;
                bool open = d.startOpen && !d.locked;
                WorldStates.Baseline(id, WorldStateKind.Door, (open ? 1 : 0) | (d.locked ? 2 : 0));
            }
            int n = 0;
            foreach (var tz in root.GetComponentsInChildren<UT_TriggerZone>(true))
            {
                if (tz == null || !ZoneRelay.TargetsPlayers(tz.entityTags) || !StaticIds.TryGet(tz.transform, out var id) || !id.IsStatic) continue;
                if (ZoneRides.Classify(tz, out _, out _, out _)) continue;
                bool walls = StartsDeathwall(tz.onEnter);
                bool enter = walls || ClosesDoor(tz.onEnter), exit = ClosesDoor(tz.onExit);
                if (!enter && !exit) continue;
                if (walls) CtLog.Info($"[Doors] zone {tz.name} ({id}) starts moving mass walls: it waits until every living player has entered it");
                Add(new Zone { Id = id, Level = level, Trigger = tz, Col = tz.GetComponent<Collider>(), GateEnter = enter, GateExit = exit, Generators = enter ? BranchGenerators(tz.onEnter) : null, Closes = enter ? DoorSwitches.Doorish(DoorSwitchTargets.Collect(tz.onEnter)) : null });
                n++;
            }
            foreach (var pr in root.GetComponentsInChildren<UT_PlayerTriggerRadius>(true))
            {
                if (pr == null || !StaticIds.TryGet(pr.transform, out var id) || !id.IsStatic || !ClosesDoor(pr.enterEvent)) continue;
                Add(new Zone { Id = id, Level = level, Radius = pr, GateEnter = true, Closes = DoorSwitches.Doorish(DoorSwitchTargets.Collect(pr.enterEvent)) });
                n++;
            }
            if (n > 0) CtLog.Debug($"[Doors] level {level}: {n} gated door zones");
        }

        private static List<UT_BranchGenerator> BranchGenerators(UnityEventBase ev)
        {
            var found = new List<UT_BranchGenerator>();
            CollectGenerators(ev, 0, new HashSet<UnityEventBase>(), found);
            return found.Count > 0 ? found : null;
        }

        private static void CollectGenerators(UnityEventBase ev, int depth, HashSet<UnityEventBase> seen, List<UT_BranchGenerator> found)
        {
            if (ev == null || depth > 6 || !seen.Add(ev)) return;
            int n = ev.GetPersistentEventCount();
            for (int i = 0; i < n; i++)
            {
                var target = ev.GetPersistentTarget(i);
                if (target == null) continue;
                string m = ev.GetPersistentMethodName(i) ?? "";
                if (target is UT_BranchGenerator g) { if (m == "Generate" && !found.Contains(g)) found.Add(g); continue; }
                foreach (var sub in CloserRules.Relayed(ev, i, target, m, CloserRules.Rules.Current))
                    CollectGenerators(sub, depth + 1, seen, found);
            }
        }

        private static void RunGenerators(Zone z, byte peer)
        {
            if (z.Generators == null || z.Generated.Contains(peer)) return;
            var who = PlayerRegistry.Get(peer);
            if (who == null || !who.Alive) return;
            z.Generated.Add(peer);
            var source = ((Component)z.Trigger ?? z.Radius).transform;
            bool pushed = TriggerActor.Push(peer, source);
            try { foreach (var g in z.Generators) if (g != null) g.Generate(); }
            catch (Exception e) { CtLog.Warn($"[Doors] zone {Name(z)} branch generator: {e.Message}"); }
            finally { if (pushed) TriggerActor.Pop(); }
        }

        private static void Add(Zone z)
        {
            var c = (Component)z.Trigger ?? z.Radius;
            _byInstance[c.GetInstanceID()] = z;
            _byId[z.Id] = z;
            if (!z.RunOnce) return;
            if (z.GateEnter && (z.Trigger != null ? GameFields.TriggerZoneHasRun(z.Trigger) : GameFields.TriggerRadiusHasRun(z.Radius))) { z.FiredEnter = true; z.EnterFires = 1; }
            if (z.GateExit && z.Trigger != null && ZoneHasRunExit(z.Trigger)) { z.FiredExit = true; z.ExitFires = 1; }
            if (z.EnterFires + z.ExitFires > 0) RecordFires(z);
        }

        public static void OnLevelForgotten(ushort level) =>
            LevelKeys.Forget(_byId, level, (_, z) =>
            {
                var c = (Component)z.Trigger ?? z.Radius;
                if (c != null) _byInstance.Remove(c.GetInstanceID());
            });


        internal static bool StartsDeathwall(UnityEventBase ev) => StartsDeathwall(ev, 0, new HashSet<UnityEventBase>());

        private static bool StartsDeathwall(UnityEventBase ev, int depth, HashSet<UnityEventBase> seen)
        {
            if (ev == null || depth > 6 || !seen.Add(ev)) return false;
            try
            {
                int n = ev.GetPersistentEventCount();
                for (int i = 0; i < n; i++)
                {
                    var target = ev.GetPersistentTarget(i);
                    if (target == null) continue;
                    string m = ev.GetPersistentMethodName(i) ?? "";
                    if (target is DEN_DeathwallManager && m.StartsWith("Start")) return true;
                    if (target is DEN_Deathwall && (m == nameof(DEN_Deathwall.ForceStart) || m == nameof(DEN_Deathwall.OnDeathwallStart))) return true;
                    foreach (var sub in CloserRules.Relayed(ev, i, target, m, CloserRules.Rules.Current))
                        if (StartsDeathwall(sub, depth + 1, seen)) return true;
                }
            }
            catch (Exception e) { CtLog.Debug("[Doors] deathwall scan: " + e.Message); }
            return false;
        }

        internal static bool ClosesDoor(UnityEventBase ev) => CloserRules.Closes(ev, LegacyScan ? CloserRules.Rules.Legacy : CloserRules.Rules.Current);

        internal static string GateKindOf(Component c, string field)
        {
            switch (c)
            {
                case UT_TriggerZone tz when ZoneRelay.TargetsPlayers(tz.entityTags) && !ZoneRides.Classify(tz, out _, out _, out _):
                    if (field == "onEnter" && (ClosesDoor(tz.onEnter) || StartsDeathwall(tz.onEnter))) return "zone: fires once every living player entered";
                    if (field == "onExit" && ClosesDoor(tz.onExit)) return "zone exit: fires once no living player is inside";
                    return null;
                case UT_PlayerTriggerRadius pr:
                    if (field == "enterEvent" && ClosesDoor(pr.enterEvent))
                        return pr.runOnce ? "radius: fires once every living player came within range"
                                          : "repeating radius: fires each time every living player has come within range again";
                    return null;
            }
            return null;
        }


        [ThreadStatic] internal static bool LegacyScan;


        [ThreadStatic] private static int _playerTrigger;
        internal static void EnterPlayerTrigger() => _playerTrigger++;
        internal static void ExitPlayerTrigger() { if (_playerTrigger > 0) _playerTrigger--; }

        internal static void EnterInit() => _init++;
        internal static void ExitInit() { if (_init > 0) _init--; }
        internal static bool Initializing => _init > 0;

        internal static int Value(UT_Door d) => (d.IsOpen() ? 1 : 0) | (d.locked ? 2 : 0);

        private static bool Synced(UT_Door d, out NetId id) => StaticIds.TryGet(d.transform, out id) && id.IsStatic;

        internal static bool BeforeOpen(UT_Door d)
        {
            if (!Net.IsClient || Initializing || Net.Suppressed || d == null || !Synced(d, out var id)) return true;
            if (d.IsOpen() || d.locked) return true;
            if (!InteractScope.Mirroring)
            {
                OpenRequests++;
                Net.Send(new DoorRequest { Id = id, Trigger = _playerTrigger > 0 }, Target.Host);
            }
            WorldStates.ScheduleReconcile(d);
            return true;
        }

        internal static bool BeforeClose(UT_Door d)
        {
            if (Net.IsHost && !Initializing && DoorSwitches.HoldClose(d, null)) return false;
            if (!Net.IsClient || Initializing || Net.Suppressed || d == null || !Synced(d, out _)) return true;
            if (d.IsOpen()) ClosesBlocked++;
            return false;
        }

        internal static void AfterChange(UT_Door d)
        {
            if (!Net.IsHost || Initializing || d == null) return;
            WorldStates.Record(d, WorldStateKind.Door, Value(d));
        }

        internal static bool Apply(UT_Door d, int value)
        {
            if (d == null) return false;
            bool open = (value & 1) != 0, locked = (value & 2) != 0;
            bool changed = false;
            if (d.IsOpen() != open)
            {
                bool wasLocked = d.locked;
                d.locked = false;
                try { if (open) d.Open(); else d.Close(); }
                finally { d.locked = wasLocked; }
                changed = true;
            }
            if (d.locked != locked) { d.SetLocked(locked); changed = true; }
            return changed;
        }

        private static void OnDoorRequest(DoorRequest m, MessageContext ctx)
        {
            if (!Net.IsHost || ctx.IsLocal) return;
            var d = InteractScope.Resolve<UT_Door>(m.Id);
            if (d == null || d.locked || d.IsOpen()) return;
            if (!InteractScope.InRange(ctx.Sender, d.transform.position, 40f)) return;
            if (!m.Trigger && Cycling(m.Id)) { CyclingIgnored++; return; }
            OpensGranted++;
            using (InteractScope.Apply())
            {
                try { d.Open(); }
                catch (Exception e) { CtLog.Warn("[Doors] open: " + e.Message); }
            }
        }

        private static bool Cycling(NetId id)
        {
            float now = Time.time;
            if (!_requestRate.TryGetValue(id, out var r) || now - r.since > 30f) r = (now, 0, r.muteUntil);
            if (now < r.muteUntil) { _requestRate[id] = r; return true; }
            r.count++;
            if (r.count >= 3) r.muteUntil = now + 60f;
            _requestRate[id] = r;
            return r.count >= 3;
        }


        internal static bool ZoneTrigger(UT_TriggerZone tz, Collider other, bool enter)
        {
            if (!Net.Active || tz == null || !_byInstance.TryGetValue(tz.GetInstanceID(), out var z)) return true;
            if (!(enter ? z.GateEnter : z.GateExit)) return true;
            if (other == null) return false;
            var tagger = other.GetComponent<ObjectTagger>();
            if (tagger == null || !tagger.HasTagInList(tz.entityTags)) return false;
            if (tz.ignoreTags != null && tz.ignoreTags.Length > 0 && tagger.HasTagInList(tz.ignoreTags)) return false;

            byte peer;
            Vector3 at;
            var local = other.GetComponentInParent<ENT_Player>();
            if (local != null) { peer = Net.LocalPeer; at = local.transform.position; }
            else
            {
                var proxy = other.GetComponentInParent<RemotePlayerProxy>();
                if (proxy == null) return Net.IsHost;
                if (!Net.IsHost) return false;
                peer = proxy.OwnerPeer;
                at = proxy.transform.position;
            }
            if (Net.IsHost && enter && !CreditPlausible(z, peer, at, 4f, "its trigger")) return false;
            if (enter && z.Generators != null) RunGenerators(z, peer);
            if (Net.IsHost) Mark(z, peer, enter);
            else
            {
                Reports++;
                Net.Send(new ZoneReport { Id = z.Id, Enter = enter }, Target.Host);
            }
            return false;
        }

        internal static bool RadiusMayRun(UT_PlayerTriggerRadius pr)
            => !Net.Active || pr == null || !_byInstance.ContainsKey(pr.GetInstanceID());

        private static void OnReport(ZoneReport m, MessageContext ctx)
        {
            if (!Net.IsHost || ctx.IsLocal || !_byId.TryGetValue(m.Id, out var z)) return;
            if (!InteractScope.InRange(ctx.Sender, z.Center, 80f)) return;
            var sender = PlayerRegistry.Get(ctx.Sender);
            if (m.Enter && sender != null && sender.TargetObject != null && !CreditPlausible(z, ctx.Sender, sender.Position, 10f, "its report")) return;
            Reports++;
            Mark(z, ctx.Sender, m.Enter);
        }

        private static bool CreditPlausible(Zone z, byte peer, Vector3 at, float margin, string via)
        {
            if (InsideZone(z, at, margin)) return true;
            if (Time.time >= z.NextImplausibleLog)
            {
                z.NextImplausibleLog = Time.time + 5f;
                CtLog.Info($"[Doors] zone {Name(z)} ({z.Id}): ignored the enter of #{peer} from {via}: the player is at {at}, outside {z.Bounds}");
            }
            return false;
        }

        private static void Mark(Zone z, byte peer, bool enter)
        {
            if (enter) { z.Entered.Add(peer); z.Inside.Add(peer); }
            else
            {
                z.Inside.Remove(peer);
                if (z.GateExit) z.ExitArmed = true;
            }
            Evaluate(z);
        }

        internal static void TickHost()
        {
            if (!Net.IsHost || _byId.Count == 0 || Time.time < _nextTick) return;
            _nextTick = Time.time + 0.2f;
            TrackArrivals();
            List<Zone> due = null;
            foreach (var z in _byId.Values)
            {
                bool watch = (z.GateEnter && !(z.RunOnce && z.FiredEnter) && (z.Entered.Count > 0 || z.Radius != null))
                             || (z.GateExit && z.ExitArmed);
                if (watch) (due ?? (due = new List<Zone>())).Add(z);
            }
            if (due != null) foreach (var z in due) Evaluate(z);
        }

        private static void TrackArrivals()
        {
            var players = PlayerRegistry.InRun;
            for (int i = 0; i < players.Count; i++)
            {
                var p = players[i];
                if (p == null) continue;
                bool was = _wasAlive.TryGetValue(p.Peer, out var w) && w;
                if (p.Alive && !was) _arrivedAt[p.Peer] = Time.time;
                _wasAlive[p.Peer] = p.Alive;
                if (p.Alive && p.TargetObject != null && _arrivedAt.TryGetValue(p.Peer, out var at) && Time.time - at < ArrivalWindow)
                    MarkPassedBehind(p);
            }
        }

        private static void MarkPassedBehind(NetPlayer p)
        {
            try
            {
                ushort lvl = p.Level != LevelSpace.NoLevel ? p.Level : LevelSpace.Locate(p.Position);
                if (!LevelSpace.TryGetLevel(lvl, out var root) || root == null) return;
                var ml = root.GetComponent<M_Level>();
                if (ml == null) return;
                Vector3 entry = ml.GetSpawnPosition();
                float pd = (p.Position - entry).sqrMagnitude;
                ushort key = NetId.LevelInstanceKey(lvl);
                foreach (var z in _byId.Values)
                    if (z.GateEnter && z.Id.LevelInstance == key && (z.Center - entry).sqrMagnitude + 1f < pd && z.Entered.Add(p.Peer))
                        CtLog.Info($"[Doors] zone {Name(z)} ({z.Id}): #{p.Peer} arrived past it (respawn or join, {Time.time - _arrivedAt[p.Peer]:0.0} s ago)");
            }
            catch (Exception e) { CtLog.Debug("[Doors] arrival: " + e.Message); }
        }

        private static bool InsideZone(Zone z, Vector3 p, float margin)
        {
            if (z.Radius != null) return (p - z.Radius.transform.position).sqrMagnitude <= z.Radius.playerVicinity * z.Radius.playerVicinity;
            if (z.Col == null) return false;
            var b = z.Col.bounds;
            b.Expand(margin * 2f);
            return b.Contains(p);
        }

        private static void Evaluate(Zone z)
        {
            if (!Net.IsHost) return;
            var c = (Component)z.Trigger ?? z.Radius;
            if (c == null) return;
            var players = PlayerRegistry.InRun;

            if (z.GateEnter && !(z.RunOnce && z.FiredEnter))
            {
                for (int i = 0; i < players.Count; i++)
                {
                    var p = players[i];
                    if (p == null) continue;
                    bool inside = p.Alive && p.TargetObject != null && !Areas.IsAway(p) && InsideZone(z, p.Position, 0.5f);
                    if (z.Radius != null)
                    {
                        if (inside && z.WasInside.Add(p.Peer)) z.Entered.Add(p.Peer);
                        else if (!inside) z.WasInside.Remove(p.Peer);
                    }
                    else if (inside) { z.Entered.Add(p.Peer); z.Inside.Add(p.Peer); RunGenerators(z, p.Peer); }
                }
                if (z.Entered.Count > 0 && AllLivingPassed(z, players) && !DoorwayHeld(z)) FireEnter(z);
            }

            if (z.GateExit && z.ExitArmed && !(z.RunOnce && z.FiredExit))
            {
                bool anyInside = false;
                for (int i = 0; i < players.Count; i++)
                {
                    var p = players[i];
                    if (p == null || !p.Alive || !z.Inside.Contains(p.Peer)) continue;
                    if (p.TargetObject != null && !InsideZone(z, p.Position, 3f)) { z.Inside.Remove(p.Peer); continue; }
                    anyInside = true;
                }
                if (!anyInside) FireExit(z);
            }
        }

        private static bool AllLivingPassed(Zone z, IReadOnlyList<NetPlayer> players, System.Text.StringBuilder why = null)
        {
            int living = 0;
            float top = z.Top;
            Bounds bounds = z.Bounds;
            for (int i = 0; i < players.Count; i++)
            {
                var p = players[i];
                if (p == null || !p.Alive) continue;
                living++;
                if (z.Entered.Contains(p.Peer)) { why?.Append($" #{p.Peer}:entered"); continue; }
                if (p.TargetObject == null || Areas.IsAway(p)) return false;
                var v = ZoneProgress.Passed(z.Level, bounds, p);
                if (v == ZoneProgress.Verdict.Passed) { why?.Append($" #{p.Peer}:level"); continue; }
                if (v == ZoneProgress.Verdict.Unknown && p.Position.y > top + PassedAboveMeters) { why?.Append($" #{p.Peer}:height"); continue; }
                return false;
            }
            return living > 0;
        }

        private static bool DoorwayHeld(Zone z)
        {
            if (z.Closes == null || z.Closes.Count == 0) return false;
            var v = DoorSwitches.Evaluate(z.Closes, NetConst.InvalidPeer, z.Center, withDetail: false);
            if (v.Text != z.HeldText)
            {
                v = DoorSwitches.Evaluate(z.Closes, NetConst.InvalidPeer, z.Center);
                if (v.Text != null) CtLog.Info($"[Doors] zone {Name(z)} ({z.Id}): every living player counts as past it, but the close waits: {v.Text} [{v.Detail}]");
                else CtLog.Info($"[Doors] zone {Name(z)} ({z.Id}): doorway clear, the close runs [{v.Detail}]");
                z.HeldText = v.Text;
            }
            return v.Text != null;
        }

        private static void FireEnter(Zone z)
        {
            var why = new System.Text.StringBuilder();
            AllLivingPassed(z, PlayerRegistry.InRun, why);
            z.Entered.Clear();
            if (z.RunOnce) z.FiredEnter = true;
            Fired++;
            CtLog.Info($"[Doors] all living players passed zone {Name(z)} ({z.Id}): closing [{why.ToString().Trim()}]");
            Net.Send(new ZoneFired { Id = z.Id, Exit = false }, Target.Others);
            z.EnterFires++;
            RecordFires(z);
            Invoke(z, false);
        }

        private static void FireExit(Zone z)
        {
            z.ExitArmed = false;
            if (z.RunOnce) z.FiredExit = true;
            Fired++;
            CtLog.Info($"[Doors] no living player left inside zone {Name(z)} ({z.Id}): exit chain");
            Net.Send(new ZoneFired { Id = z.Id, Exit = true }, Target.Others);
            z.ExitFires++;
            RecordFires(z);
            Invoke(z, true);
        }

        private static string Name(Zone z) => z.Trigger != null ? z.Trigger.name : z.Radius != null ? z.Radius.name : "?";

        private static void OnFired(ZoneFired m, MessageContext ctx)
        {
            if (Net.IsHost || !ctx.FromHost) return;
            if (InteractReplay.MustDefer(m.Id)) { InteractReplay.Defer(m.Id, "zone chain", () => OnFired(m, ctx)); return; }
            if (!_byId.TryGetValue(m.Id, out var z)) return;
            ReplayZone(z, m.Exit);
        }

        private static void ReplayZone(Zone z, bool exit)
        {
            if (exit) { if (z.RunOnce) z.FiredExit = true; }
            else if (z.RunOnce) z.FiredEnter = true;
            Replayed++;
            if (exit) z.ExitFires++; else z.EnterFires++;
            using (Net.Suppress()) Invoke(z, exit);
        }

        private static void RecordFires(Zone z) =>
            WorldStates.Record((Component)z.Trigger ?? z.Radius, WorldStateKind.ZoneFires, Mathf.Min(z.EnterFires, 0xFFF) | (Mathf.Min(z.ExitFires, 0xFFF) << 12));

        internal static int CatchUpZone(NetId id, int value)
        {
            if (Net.IsHost) return 0;
            if (!_byId.TryGetValue(id, out var z)) { CtLog.Info($"[Doors] zone {id}: host ran its chain {value & 0xFFF}+{(value >> 12) & 0xFFF}x, but it is not a gated zone here"); return 0; }
            int enter = value & 0xFFF, exit = (value >> 12) & 0xFFF, ran = 0;
            while (z.EnterFires < enter || z.ExitFires < exit)
            {
                ReplayZone(z, z.EnterFires >= enter);
                if (++ran >= 16) break;
            }
            if (ran > 0) CtLog.Info($"[Doors] zone {Name(z)} ({id}): caught up {ran} missed chain run(s) (host enter {enter} exit {exit})");
            return ran;
        }

        [ThreadStatic] private static int _gatedChain;
        internal static bool InGatedChain => _gatedChain > 0;

        [ThreadStatic] private static Zone _chainZone;
        internal static bool GateOwnsGenerate => _chainZone != null && _chainZone.Generators != null && (!Net.IsHost || _chainZone.Generated.Count > 0);

        private static void Invoke(Zone z, bool exit)
        {
            var outer = _chainZone;
            _chainZone = z;
            _gatedChain++;
            try
            {
                var target = ENT_Player.playerObject != null ? ENT_Player.playerObject.transform : ((Component)z.Trigger ?? z.Radius).transform;
                if (z.Trigger != null)
                {
                    if (exit) { if (z.RunOnce) ZoneHasRunExit(z.Trigger) = true; z.Trigger.onExit?.Invoke(target); }
                    else { if (z.RunOnce) GameFields.TriggerZoneHasRun(z.Trigger) = true; z.Trigger.onEnter?.Invoke(target); }
                }
                else if (z.Radius != null && !exit)
                {
                    if (z.RunOnce) GameFields.TriggerRadiusHasRun(z.Radius) = true;
                    z.Radius.enterEvent?.Invoke();
                }
            }
            catch (Exception e) { CtLog.Warn($"[Doors] zone {Name(z)} chain: {e.Message}"); }
            finally { _gatedChain--; _chainZone = outer; }
        }

        internal static string DevFires()
        {
            var sb = new System.Text.StringBuilder();
            foreach (var z in _byId.Values)
                if (z.EnterFires > 0 || z.ExitFires > 0) sb.Append($" {Name(z)}={z.EnterFires}/{z.ExitFires}");
            return sb.Length == 0 ? " no zone chains ran" : sb.ToString();
        }

        public static string Describe()
        {
            int waiting = 0;
            foreach (var z in _byId.Values) if (z.Entered.Count > 0 || z.ExitArmed) waiting++;
            return $"doors gatedZones={_byId.Count} waiting={waiting} fired={Fired} replayed={Replayed} reports={Reports} openReq={OpenRequests} granted={OpensGranted} closesBlocked={ClosesBlocked} cyclingIgnored={CyclingIgnored}";
        }
    }
}
