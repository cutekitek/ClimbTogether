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
    /// <summary>
    /// Doors (UT_Door) and the player trigger zones that close them.
    /// <para>Vanilla: doors have no code callers at all; level prefabs wire them through UnityEvents. "Closes behind
    /// the player" is a UT_TriggerZone (entity tag "Player") whose onEnter calls UT_Door.Close/Deactivate/Toggle, either
    /// directly or through a UT_EventController / UT_ActivatableController, or a run-once UT_PlayerTriggerRadius. Each
    /// machine fires those zones for its own local player only, so in a session doors closed per machine.</para>
    /// <list type="bullet">
    /// <item><b>Door state</b> (open, locked) is host-authoritative world state (<see cref="WorldStateKind.Door"/>
    /// through WorldStates: live batches, level requests, join ledger). Clients never close a door on their own (only
    /// host values / host-fired zones do); a client-local open (proximity trigger etc.) is shown at once and sent to the
    /// host as a <see cref="DoorRequest"/> (mirrored button chains are run by the host anyway); doors that keep cycling
    /// on a client timer are left to the host's own cycle.</item>
    /// <item><b>Gated zones</b>: player trigger zones whose onEnter (or onExit) chain closes a door are evaluated by the
    /// host for ALL living players. Each peer reports its own player entering/leaving (<see cref="ZoneReport"/>); the
    /// host also counts players it sees inside the zone bounds and players far above it (already passed, e.g.
    /// respawned at a breakroom; a player who appears alive inside a level counts as past the zones between the level
    /// entry and their spot). Only when every living player has passed does the host run the chain and tell the
    /// clients (<see cref="ZoneFired"/>), who replay it for their own player. An onExit that closes a door fires once no
    /// living player is inside any more.</item>
    /// </list>
    /// </summary>
    public static class Doors
    {
        /// <summary>A living player this far above a gated zone counts as having passed it.</summary>
        public const float PassedAboveMeters = 20f;

        private static readonly HashSet<string> CloseMethods = new HashSet<string> { "Close", "Deactivate", "Toggle", "ToggleActivated", "SetOpenAmount", "AddOpenAmount" };
        private static readonly HashSet<string> ControllerCloseMethods = new HashSet<string>
            { "Deactivate", "DeactivateGroups", "DeactivateAllGroups", "SoloActivateGroups", "ToggleGroup", "ToggleAllGroups", "ToggleActivated", "SetGroupState", "SetGroupStates" };

        internal static readonly AccessTools.FieldRef<UT_TriggerZone, bool> ZoneHasRun = AccessTools.FieldRefAccess<UT_TriggerZone, bool>("hasRun");
        internal static readonly AccessTools.FieldRef<UT_TriggerZone, bool> ZoneHasRunExit = AccessTools.FieldRefAccess<UT_TriggerZone, bool>("hasRunExit");
        internal static readonly AccessTools.FieldRef<UT_PlayerTriggerRadius, bool> RadiusHasRun = AccessTools.FieldRefAccess<UT_PlayerTriggerRadius, bool>("hasRun");

        private sealed class Zone
        {
            public NetId Id;
            public UT_TriggerZone Trigger;
            public UT_PlayerTriggerRadius Radius;
            public Collider Col;
            public bool GateEnter, GateExit;
            public bool FiredEnter, FiredExit;          // run-once bookkeeping
            public bool ExitArmed;                      // someone left since the last exit fire
            public readonly HashSet<byte> Entered = new HashSet<byte>();
            public readonly HashSet<byte> Inside = new HashSet<byte>();

            public bool RunOnce => Trigger != null ? Trigger.runOnce : Radius != null && Radius.runOnce;
            public Vector3 Center => Col != null ? Col.bounds.center : (Trigger != null ? Trigger.transform.position : Radius != null ? Radius.transform.position : Vector3.zero);
            public float Top => Col != null ? Col.bounds.max.y : Center.y + (Radius != null ? Radius.playerVicinity : 0f);
        }

        private static readonly Dictionary<int, Zone> _byInstance = new Dictionary<int, Zone>();
        private static readonly Dictionary<NetId, Zone> _byId = new Dictionary<NetId, Zone>();
        private static float _nextTick;
        /// <summary>Host: last seen alive state per peer, and when a player (re)appeared alive (respawn / join).</summary>
        private static readonly Dictionary<byte, bool> _wasAlive = new Dictionary<byte, bool>();
        private static readonly Dictionary<byte, float> _arrivedAt = new Dictionary<byte, float>();
        public const float ArrivalWindow = 8f;
        [ThreadStatic] private static int _init;

        public static int GatedZones => _byId.Count;
        public static int Reports, Fired, Replayed, OpenRequests, OpensGranted, ClosesBlocked, CyclingIgnored;
        /// <summary>Host: non-trigger open requests per door (window start, count, ignored until).</summary>
        private static readonly Dictionary<NetId, (float since, int count, float muteUntil)> _requestRate = new Dictionary<NetId, (float, int, float)>();

        public static void Init()
        {
            Net.On<ZoneReport>(OnReport);
            Net.On<ZoneFired>(OnFired);
            Net.On<DoorRequest>(OnDoorRequest);
        }

        public static void Reset() { if (_byId.Count > 0) CtLog.Info($"[Doors] reset ({_byId.Count} gated zones dropped)"); _byInstance.Clear(); _byId.Clear(); _wasAlive.Clear(); _arrivedAt.Clear(); _requestRate.Clear(); }

        public static void OnPeerLeft(byte peer)
        {
            _wasAlive.Remove(peer); _arrivedAt.Remove(peer);
            foreach (var z in _byId.Values) { z.Entered.Remove(peer); z.Inside.Remove(peer); }
        }

        // ======================= level lifecycle =======================

        public static void OnLevelIndexed(ushort level, Transform root)
        {
            if (!Net.Active || root == null) return;
            foreach (var d in root.GetComponentsInChildren<UT_Door>(true))
            {
                if (d == null || !StaticIds.TryGet(d.transform, out var id) || !id.IsStatic) continue;
                // the state Initialize() will produce (Start has not run yet): identical on every peer, never sent
                bool open = d.startOpen && !d.locked;
                WorldStates.Baseline(id, WorldStateKind.Door, (open ? 1 : 0) | (d.locked ? 2 : 0));
            }
            int n = 0;
            foreach (var tz in root.GetComponentsInChildren<UT_TriggerZone>(true))
            {
                if (tz == null || !TargetsPlayers(tz.entityTags) || !StaticIds.TryGet(tz.transform, out var id) || !id.IsStatic) continue;
                bool enter = SafeCloses(tz.onEnter), exit = SafeCloses(tz.onExit);
                if (!enter && !exit) continue;
                Add(new Zone { Id = id, Trigger = tz, Col = tz.GetComponent<Collider>(), GateEnter = enter, GateExit = exit });
                n++;
            }
            foreach (var pr in root.GetComponentsInChildren<UT_PlayerTriggerRadius>(true))
            {
                if (pr == null || !pr.runOnce || !StaticIds.TryGet(pr.transform, out var id) || !id.IsStatic || !SafeCloses(pr.enterEvent)) continue;
                Add(new Zone { Id = id, Radius = pr, GateEnter = true });
                n++;
            }
            if (n > 0) CtLog.Info($"[Doors] level {level}: {n} gated door zones");
        }

        private static void Add(Zone z)
        {
            var c = (Component)z.Trigger ?? z.Radius;
            _byInstance[c.GetInstanceID()] = z;
            _byId[z.Id] = z;
        }

        public static void OnLevelForgotten(ushort level)
        {
            ushort key = NetId.LevelInstanceKey(level);
            List<NetId> rm = null;
            foreach (var id in _byId.Keys) if (id.LevelInstance == key) (rm ?? (rm = new List<NetId>())).Add(id);
            if (rm == null) return;
            foreach (var id in rm)
            {
                var z = _byId[id];
                _byId.Remove(id);
                var c = (Component)z.Trigger ?? z.Radius;
                if (c != null) _byInstance.Remove(c.GetInstanceID());
            }
        }

        private static bool TargetsPlayers(string[] tags)
        {
            if (tags == null) return false;
            foreach (var t in tags) if (t == "Player") return true;
            return false;
        }

        // ======================= "does this event close a door?" =======================

        private static bool SafeCloses(UnityEventBase ev)
        {
            try { return ClosesDoor(ev, 0); }
            catch (Exception e) { CtLog.Debug("[Doors] event scan: " + e.Message); return false; }
        }

        private static bool ClosesDoor(UnityEventBase ev, int depth)
        {
            if (ev == null || depth > 4) return false;
            int n = ev.GetPersistentEventCount();
            for (int i = 0; i < n; i++)
            {
                var target = ev.GetPersistentTarget(i);
                string m = ev.GetPersistentMethodName(i) ?? "";
                if (target == null) continue;
                if (target is UT_Door)
                {
                    if (CloseMethods.Contains(m)) return true;
                }
                else if (target is UT_EventController ec && ec.events != null)
                {
                    string name = m == "PlayEvent" ? StringArg(ev, i) : null;
                    if (m != "PlayEvent" && m != "PlayAllEvents") continue;
                    foreach (var c in ec.events)
                    {
                        if (c == null) continue;
                        if (name != null && c.name != name && !IsFalseEventOf(ec, name, c.name)) continue;
                        if (ClosesDoor(c.playEvents, depth + 1)) return true;
                    }
                }
                else if (target is UT_ActivatableController ac)
                {
                    if (ControllerCloseMethods.Contains(m) && ControllerHasDoor(ac, depth)) return true;
                    if (ClosesDoor(ac.activateEvent, depth + 1) || ClosesDoor(ac.deactivateEvent, depth + 1)) return true;
                }
                else if (target is UT_Toggle tg && !LegacyScan)
                {
                    // toggles driving doors / bulkheads (HabBlue doors: deactivateEvent → SetAnimatorBool("Open:false"),
                    // many barriers: activateEvent → UT_Door.Close)
                    bool on = m == "Activate" || (m == "SetState" && BoolArg(ev, i)), off = m == "Deactivate" || (m == "SetState" && !BoolArg(ev, i));
                    bool flip = m == "Toggle" || m == "ToggleActivated";
                    if ((on || flip) && ClosesDoor(tg.activateEvent, depth + 1)) return true;
                    if ((off || flip) && ClosesDoor(tg.deactivateEvent, depth + 1)) return true;
                }
                else if (target is UT_Timer tm && !LegacyScan)
                {
                    // a zone that starts a door timer (airlocks): the timer's door close counts as the zone's
                    if (m == "Play")
                    {
                        if (ClosesDoor(tm.endEvent, depth + 1)) return true;
                        if (tm.otherEvents != null) foreach (var oe in tm.otherEvents) if (oe != null && ClosesDoor(oe.timeEvent, depth + 1)) return true;
                    }
                }
                else if (target is UT_SimpleAnimatorController)
                {
                    // animator hatches (Silos "SiloDoor" Close Trigger: SetAnimatorBool("close:true")), see Hatches
                    if (m == "SetAnimatorBool" && Hatches.IsClosingArg(StringArg(ev, i))) return true;
                }
                else if (target is Animator)
                {
                    // animator-driven doors/shutters: SetTrigger("Close") and similar
                    string s = StringArg(ev, i);
                    if (s != null && (s.IndexOf("close", StringComparison.OrdinalIgnoreCase) >= 0 || s.IndexOf("shut", StringComparison.OrdinalIgnoreCase) >= 0)) return true;
                }
            }
            return false;
        }

        private static bool IsFalseEventOf(UT_EventController ec, string played, string candidate)
        {
            foreach (var c in ec.events)
                if (c != null && c.name == played && !string.IsNullOrEmpty(c.falseEventName) && c.falseEventName == candidate) return true;
            return false;
        }

        /// <summary>Does a group of this controller hold a door, or a toggle / nested controller that closes one?</summary>
        private static bool ControllerHasDoor(UT_ActivatableController ac, int depth)
        {
            if (ac.activatableGroups == null || depth > 4) return false;
            foreach (var g in ac.activatableGroups)
            {
                if (g?.activatables == null) continue;
                foreach (var go in g.activatables)
                {
                    if (go == null) continue;
                    if (go.GetComponent<UT_Door>() != null) return true;
                    if (LegacyScan) continue;
                    var tg = go.GetComponent<UT_Toggle>();
                    if (tg != null && (ClosesDoor(tg.activateEvent, depth + 1) || ClosesDoor(tg.deactivateEvent, depth + 1))) return true;
                    var sub = go.GetComponent<UT_ActivatableController>();
                    if (sub != null && sub != ac && ControllerHasDoor(sub, depth + 1)) return true;
                }
            }
            return false;
        }

        private static FieldInfo _fBool;

        private static bool BoolArg(UnityEventBase ev, int index)
        {
            try
            {
                if (_fGroup == null) _fGroup = AccessTools.Field(typeof(UnityEventBase), "m_PersistentCalls");
                var group = _fGroup?.GetValue(ev);
                if (group == null) return false;
                if (_fCalls == null) _fCalls = AccessTools.Field(group.GetType(), "m_Calls");
                if (!(_fCalls?.GetValue(group) is IList calls) || index >= calls.Count || calls[index] == null) return false;
                var call = calls[index];
                if (_fArgs == null) _fArgs = AccessTools.Field(call.GetType(), "m_Arguments");
                var args = _fArgs?.GetValue(call);
                if (args == null) return false;
                if (_fBool == null) _fBool = AccessTools.Field(args.GetType(), "m_BoolArgument");
                return _fBool?.GetValue(args) is bool b && b;
            }
            catch { return false; }
        }

        /// <summary>Dev / tests: would a player zone or radius with this event be gated?</summary>
        internal static bool ClosesDoorPublic(UnityEventBase ev) => SafeCloses(ev);

        /// <summary>Dev: evaluate with the rules before the toggle / timer fix (no toggles, timers, nested controllers).</summary>
        [ThreadStatic] internal static bool LegacyScan;

        private static FieldInfo _fGroup, _fCalls, _fArgs, _fString;

        /// <summary>The string argument of persistent call <paramref name="index"/> (UnityEvent internals), or null.</summary>
        private static string StringArg(UnityEventBase ev, int index)
        {
            try
            {
                if (_fGroup == null) _fGroup = AccessTools.Field(typeof(UnityEventBase), "m_PersistentCalls");
                var group = _fGroup?.GetValue(ev);
                if (group == null) return null;
                if (_fCalls == null) _fCalls = AccessTools.Field(group.GetType(), "m_Calls");
                if (!(_fCalls?.GetValue(group) is IList calls) || index >= calls.Count || calls[index] == null) return null;
                var call = calls[index];
                if (_fArgs == null) _fArgs = AccessTools.Field(call.GetType(), "m_Arguments");
                var args = _fArgs?.GetValue(call);
                if (args == null) return null;
                if (_fString == null) _fString = AccessTools.Field(args.GetType(), "m_StringArgument");
                return _fString?.GetValue(args) as string;
            }
            catch { return null; }
        }

        // ======================= door state =======================

        [ThreadStatic] private static int _playerTrigger;
        /// <summary>A vanilla player trigger (UT_TriggerZone / UT_PlayerTriggerRadius) is running its chain here.</summary>
        internal static void EnterPlayerTrigger() => _playerTrigger++;
        internal static void ExitPlayerTrigger() { if (_playerTrigger > 0) _playerTrigger--; }

        internal static void EnterInit() => _init++;
        internal static void ExitInit() { if (_init > 0) _init--; }
        internal static bool Initializing => _init > 0;

        internal static int Value(UT_Door d) => (d.IsOpen() ? 1 : 0) | (d.locked ? 2 : 0);

        private static bool Synced(UT_Door d, out NetId id) => StaticIds.TryGet(d.transform, out id) && id.IsStatic;

        /// <summary>UT_Door.Open prefix (client). True = run vanilla.
        /// <list type="bullet">
        /// <item>host value / host-fired zone / remote press (Suppressed), Start-time setup: vanilla;</item>
        /// <item>our own mirrored button chain: shown at once (the host runs the same chain), reconciled later;</item>
        /// <item>any other local chain (proximity trigger, hand/look trigger, delayed event): shown at once and
        /// requested from the host (which ignores doors that keep cycling on their own), reconciled later.</item>
        /// </list></summary>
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

        /// <summary>UT_Door.Close prefix. Clients never close a synced door themselves (it could trap a teammate and
        /// would desync geometry); host values and host-fired zones do. True = run vanilla.</summary>
        internal static bool BeforeClose(UT_Door d)
        {
            if (!Net.IsClient || Initializing || Net.Suppressed || d == null || !Synced(d, out _)) return true;
            if (d.IsOpen()) ClosesBlocked++;
            return false;
        }

        /// <summary>Open/Close/SetLocked postfix (host): record the authoritative value.</summary>
        internal static void AfterChange(UT_Door d)
        {
            if (!Net.IsHost || Initializing || d == null) return;
            WorldStates.Record(d, WorldStateKind.Door, Value(d));
        }

        /// <summary>Client: apply a host value (inside WorldStates' apply scope). True if something changed.</summary>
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
                try { d.Open(); }          // postfix records + broadcasts
                catch (Exception e) { CtLog.Warn("[Doors] open: " + e.Message); }
            }
        }

        /// <summary>Host: a door whose client copy keeps asking to open outside player triggers is driven by a local
        /// timer/cycle on that client: the host's own cycle is authoritative, so such requests are ignored.</summary>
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

        // ======================= gated zones =======================

        /// <summary>UT_TriggerZone.OnTriggerEnter / OnTriggerExit prefix. True = run vanilla.</summary>
        internal static bool ZoneTrigger(UT_TriggerZone tz, Collider other, bool enter)
        {
            if (!Net.Active || tz == null || !_byInstance.TryGetValue(tz.GetInstanceID(), out var z)) return true;
            if (!(enter ? z.GateEnter : z.GateExit)) return true;
            if (other == null) return false;
            var tagger = other.GetComponent<ObjectTagger>();
            if (tagger == null || !tagger.HasTagInList(tz.entityTags)) return false;
            if (tz.ignoreTags != null && tz.ignoreTags.Length > 0 && tagger.HasTagInList(tz.ignoreTags)) return false;

            byte peer;
            if (other.GetComponentInParent<ENT_Player>() != null) peer = Net.LocalPeer;
            else
            {
                var proxy = other.GetComponentInParent<RemotePlayerProxy>();
                if (proxy == null) return Net.IsHost;   // another entity with a matching tag: host runs it as vanilla
                if (!Net.IsHost) return false;
                peer = proxy.OwnerPeer;
            }
            if (Net.IsHost) Mark(z, peer, enter);
            else
            {
                Reports++;
                Net.Send(new ZoneReport { Id = z.Id, Enter = enter }, Target.Host);
            }
            return false;
        }

        /// <summary>UT_PlayerTriggerRadius.FixedUpdate prefix: gated radius triggers are evaluated by the host tick.</summary>
        internal static bool RadiusMayRun(UT_PlayerTriggerRadius pr)
            => !Net.Active || pr == null || !_byInstance.ContainsKey(pr.GetInstanceID());

        private static void OnReport(ZoneReport m, MessageContext ctx)
        {
            if (!Net.IsHost || ctx.IsLocal || !_byId.TryGetValue(m.Id, out var z)) return;
            if (!InteractScope.InRange(ctx.Sender, z.Center, 80f)) return;
            Reports++;
            Mark(z, ctx.Sender, m.Enter);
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

        /// <summary>
        /// A player who appears alive somewhere (breakroom respawn, join) never crossed the zones behind that spot.
        /// For <see cref="ArrivalWindow"/> seconds, gated zones of the player's level that are closer to the level's entry point
        /// than the player count as passed by them (otherwise a door behind a respawned player would wait forever).
        /// </summary>
        private static void TrackArrivals()
        {
            var players = PlayerRegistry.All;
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
                    if (z.GateEnter && z.Id.LevelInstance == key && (z.Center - entry).sqrMagnitude + 1f < pd) z.Entered.Add(p.Peer);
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
            var players = PlayerRegistry.All;

            if (z.GateEnter && !(z.RunOnce && z.FiredEnter))
            {
                // players the host can see inside the zone count as entered (proxies rarely fire triggers)
                for (int i = 0; i < players.Count; i++)
                {
                    var p = players[i];
                    if (p != null && p.Alive && p.TargetObject != null && InsideZone(z, p.Position, 0.5f)) { z.Entered.Add(p.Peer); z.Inside.Add(p.Peer); }
                }
                if (z.Entered.Count > 0 && AllLivingPassed(z, players)) FireEnter(z);
            }

            if (z.GateExit && z.ExitArmed && !(z.RunOnce && z.FiredExit))
            {
                bool anyInside = false;
                for (int i = 0; i < players.Count; i++)
                {
                    var p = players[i];
                    if (p == null || !p.Alive || !z.Inside.Contains(p.Peer)) continue;
                    // fallback for a lost exit: clearly outside the zone
                    if (p.TargetObject != null && !InsideZone(z, p.Position, 3f)) { z.Inside.Remove(p.Peer); continue; }
                    anyInside = true;
                }
                if (!anyInside) FireExit(z);
            }
        }

        private static bool AllLivingPassed(Zone z, IReadOnlyList<NetPlayer> players)
        {
            int living = 0;
            float top = z.Top;
            for (int i = 0; i < players.Count; i++)
            {
                var p = players[i];
                if (p == null || !p.Alive) continue;
                living++;
                if (z.Entered.Contains(p.Peer)) continue;
                if (p.TargetObject != null && p.Position.y > top + PassedAboveMeters) continue;   // already well past it
                return false;
            }
            return living > 0;
        }

        private static void FireEnter(Zone z)
        {
            z.Entered.Clear();
            if (z.RunOnce) z.FiredEnter = true;
            Fired++;
            CtLog.Info($"[Doors] all living players passed zone {Name(z)} ({z.Id}): closing");
            Net.Send(new ZoneFired { Id = z.Id, Exit = false }, Target.Others);
            Invoke(z, false);
        }

        private static void FireExit(Zone z)
        {
            z.ExitArmed = false;
            if (z.RunOnce) z.FiredExit = true;
            Fired++;
            CtLog.Info($"[Doors] no living player left inside zone {Name(z)} ({z.Id}): exit chain");
            Net.Send(new ZoneFired { Id = z.Id, Exit = true }, Target.Others);
            Invoke(z, true);
        }

        private static string Name(Zone z) => z.Trigger != null ? z.Trigger.name : z.Radius != null ? z.Radius.name : "?";

        private static void OnFired(ZoneFired m, MessageContext ctx)
        {
            if (Net.IsHost || !ctx.FromHost || !_byId.TryGetValue(m.Id, out var z)) return;
            if (m.Exit) { if (z.RunOnce) z.FiredExit = true; }
            else if (z.RunOnce) z.FiredEnter = true;
            Replayed++;
            // replay for our own player: door closes are allowed (host-originated), world effects stay with the host
            using (Net.Suppress()) Invoke(z, m.Exit);
        }

        private static void Invoke(Zone z, bool exit)
        {
            try
            {
                var target = ENT_Player.playerObject != null ? ENT_Player.playerObject.transform : ((Component)z.Trigger ?? z.Radius).transform;
                if (z.Trigger != null)
                {
                    if (exit) { if (z.RunOnce) ZoneHasRunExit(z.Trigger) = true; z.Trigger.onExit?.Invoke(target); }
                    else { if (z.RunOnce) ZoneHasRun(z.Trigger) = true; z.Trigger.onEnter?.Invoke(target); }
                }
                else if (z.Radius != null && !exit)
                {
                    RadiusHasRun(z.Radius) = true;
                    z.Radius.enterEvent?.Invoke();
                }
            }
            catch (Exception e) { CtLog.Warn($"[Doors] zone {Name(z)} chain: {e.Message}"); }
        }

        public static string Describe()
        {
            int waiting = 0;
            foreach (var z in _byId.Values) if (z.Entered.Count > 0 || z.ExitArmed) waiting++;
            return $"doors gatedZones={_byId.Count} waiting={waiting} fired={Fired} replayed={Replayed} reports={Reports} openReq={OpenRequests} granted={OpensGranted} closesBlocked={ClosesBlocked} cyclingIgnored={CyclingIgnored}";
        }
    }
}
