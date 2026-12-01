using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    /// <summary>
    /// Host-authoritative state of event-driven world devices that have no SaveableObject format: electrifiers
    /// (power), lamps (fade target), radios (playing / track), denizen security lockouts (cleared), bear traps (dead),
    /// warp fissures (peeked / open), item printers (crafts left), doors (UT_Door open / locked, see <see cref="Doors"/>)
    /// and static breakables (UT_Damage destroyed, see <see cref="Breakables"/>).
    /// <list type="bullet">
    /// <item>Every peer still runs the device's own UnityEvent chain from replicated inputs (buttons, levers), so
    /// changes show without latency; the host's value wins.</item>
    /// <item>Host: patches call <see cref="Record"/>; changed values are batched once per frame to the others.</item>
    /// <item>Client: applies host values under <see cref="InteractScope.Apply"/>. Electrifiers changed locally (local
    /// trigger zones, timers) are reconciled to the last host value after <see cref="ReconcileDelay"/> s.</item>
    /// <item>Join / late levels: host values of every object changed since its level was indexed are sent in the join
    /// ledger and answered on <see cref="DeviceStateRequest"/>; unresolvable ids wait for their level.</item>
    /// </list>
    /// </summary>
    public static class WorldStates
    {
        public const float ReconcileDelay = 3f;

        internal static readonly AccessTools.FieldRef<ENV_DenizenSecurityLockout, bool> LockoutFinished = AccessTools.FieldRefAccess<ENV_DenizenSecurityLockout, bool>("hasFinished");
        internal static readonly AccessTools.FieldRef<ENV_Radio, ENV_RadioStation.RadioTrack> RadioTrack = AccessTools.FieldRefAccess<ENV_Radio, ENV_RadioStation.RadioTrack>("currentTrack");
        internal static readonly AccessTools.FieldRef<ENV_ItemPrinter, int> PrinterCrafts = AccessTools.FieldRefAccess<ENV_ItemPrinter, int>("curCrafts");

        /// <summary>Host: authoritative value (baseline at index + changes). Client: last value known from the host.</summary>
        private static readonly Dictionary<NetId, (WorldStateKind kind, int value)> _known = new Dictionary<NetId, (WorldStateKind, int)>();
        /// <summary>Host: ids changed since their level was indexed (what joiners / late levels need).</summary>
        private static readonly HashSet<NetId> _changed = new HashSet<NetId>();
        private static readonly HashSet<NetId> _dirty = new HashSet<NetId>();
        private static readonly Dictionary<NetId, (WorldStateKind kind, int value)> _pending = new Dictionary<NetId, (WorldStateKind, int)>();
        private static readonly Dictionary<NetId, float> _reconcile = new Dictionary<NetId, float>();

        public static int Sent, Applied, Reconciled;

        public static void Init()
        {
            Net.On<WorldStateBatch>(OnBatch);
            Net.On<DeviceStateRequest>(OnLevelRequest);
        }

        public static void Reset() { _known.Clear(); _changed.Clear(); _dirty.Clear(); _pending.Clear(); _reconcile.Clear(); }

        // ---------------- level lifecycle ----------------

        public static void OnLevelIndexed(ushort level, Transform root)
        {
            if (!Net.Active || root == null) return;
            // baseline: identical on every peer (same level prefab), so it is never sent
            foreach (var e in root.GetComponentsInChildren<ENV_Electrifier>(true))
                if (StaticIds.TryGet(e.transform, out var id) && !_known.ContainsKey(id)) _known[id] = (WorldStateKind.Electrifier, e.active ? 1 : 0);
            ApplyPending();
        }

        public static void OnLevelForgotten(ushort level)
        {
            ushort key = NetId.LevelInstanceKey(level);
            Prune(_known.Keys, key, id => { _known.Remove(id); _changed.Remove(id); _dirty.Remove(id); _reconcile.Remove(id); });
            Prune(_pending.Keys, key, id => _pending.Remove(id));
        }

        private static void Prune(IEnumerable<NetId> keys, ushort key, Action<NetId> remove)
        {
            List<NetId> rm = null;
            foreach (var id in keys) if (id.LevelInstance == key) (rm ?? (rm = new List<NetId>())).Add(id);
            if (rm != null) foreach (var id in rm) remove(id);
        }

        /// <summary>Every peer, at level index: the prefab value of a device (never sent; changes are compared to it).</summary>
        public static void Baseline(NetId id, WorldStateKind kind, int value)
        {
            if (id.IsStatic && !_known.ContainsKey(id)) _known[id] = (kind, value);
        }

        // ---------------- host ----------------

        /// <summary>Host: a device's authoritative value is now <paramref name="value"/>.</summary>
        public static void Record(Component c, WorldStateKind kind, int value)
        {
            if (!Net.IsHost || c == null || !StaticIds.TryGet(c.transform, out var id) || !id.IsStatic) return;
            if (_known.TryGetValue(id, out var cur) && cur.kind == kind && cur.value == value) return;
            _known[id] = (kind, value);
            _changed.Add(id);
            _dirty.Add(id);
        }

        internal static void TickHost()
        {
            if (!Net.IsHost || _dirty.Count == 0) return;
            var list = new List<WorldStateEntry>(_dirty.Count);
            foreach (var id in _dirty)
                if (_known.TryGetValue(id, out var s)) list.Add(new WorldStateEntry { Id = id, Kind = s.kind, Value = s.value });
            _dirty.Clear();
            SendChunks(list, Target.Others);
        }

        private static void SendChunks(List<WorldStateEntry> list, Target target)
        {
            for (int i = 0; i < list.Count; i += 128)
            {
                int n = Math.Min(128, list.Count - i);
                Net.Send(new WorldStateBatch { Entries = list.GetRange(i, n).ToArray() }, target);
                Sent += n;
            }
        }

        private static void OnLevelRequest(DeviceStateRequest m, MessageContext ctx)
        {
            if (!Net.IsHost || ctx.IsLocal) return;
            ushort key = NetId.LevelInstanceKey(m.Level);
            var list = new List<WorldStateEntry>();
            foreach (var id in _changed)
                if (id.LevelInstance == key && _known.TryGetValue(id, out var s)) list.Add(new WorldStateEntry { Id = id, Kind = s.kind, Value = s.value });
            if (list.Count > 0) SendChunks(list, Target.ToPeer(ctx.Sender));
        }

        internal static void WriteAll(BitWriter w)
        {
            var list = new List<WorldStateEntry>();
            foreach (var id in _changed)
                if (_known.TryGetValue(id, out var s)) list.Add(new WorldStateEntry { Id = id, Kind = s.kind, Value = s.value });
            new WorldStateBatch { Entries = list.ToArray() }.Write(w);
        }

        internal static void ReadAll(BitReader r)
        {
            var b = default(WorldStateBatch);
            b.Read(r);
            if (r.Overflow || b.Entries == null) return;
            foreach (var e in b.Entries) _pending[e.Id] = (e.Kind, e.Value);
            ApplyPending();
        }

        // ---------------- client ----------------

        private static void OnBatch(WorldStateBatch m, MessageContext ctx)
        {
            if (!ctx.FromHost || Net.IsHost || m.Entries == null) return;
            foreach (var e in m.Entries) _pending[e.Id] = (e.Kind, e.Value);
            ApplyPending();
        }

        private static void ApplyPending()
        {
            if (Net.IsHost || _pending.Count == 0) return;
            List<NetId> done = null;
            foreach (var kv in _pending)
            {
                if (!StaticIds.TryResolve(kv.Key, out var t) || t == null) continue;
                _known[kv.Key] = kv.Value;
                _reconcile.Remove(kv.Key);
                try { if (Apply(t, kv.Value.kind, kv.Value.value)) Applied++; }
                catch (Exception e) { CtLog.Warn($"[WorldStates] apply {kv.Value.kind} {kv.Key}: {e.Message}"); }
                (done ?? (done = new List<NetId>())).Add(kv.Key);
            }
            if (done != null) foreach (var id in done) _pending.Remove(id);
        }

        /// <summary>
        /// Client: re-apply the host's door / hatch / electrifier values of these levels now and again after
        /// <paramref name="again"/> s. Used after replayed interactions (InteractReplay): a replayed chain may reopen a
        /// door that the host closed afterwards; the host's value is the end state.
        /// </summary>
        internal static int Reassert(ICollection<ushort> levelKeys, float again)
        {
            if (Net.IsHost || levelKeys == null || levelKeys.Count == 0) return 0;
            int n = 0;
            foreach (var kv in _known)
            {
                var k = kv.Value.kind;
                if ((k != WorldStateKind.Door && k != WorldStateKind.Hatch && k != WorldStateKind.Electrifier) || !levelKeys.Contains(kv.Key.LevelInstance)) continue;
                if (!StaticIds.TryResolve(kv.Key, out var t) || t == null) continue;
                try { if (Apply(t, k, kv.Value.value)) { n++; Reconciled++; } }
                catch (Exception e) { CtLog.Warn("[WorldStates] reassert: " + e.Message); }
                if (again > 0f) _reconcile[kv.Key] = Time.time + again;
            }
            return n;
        }

        /// <summary>Client: an electrifier changed locally outside a host apply; check it against the host later.</summary>
        internal static void ScheduleReconcile(Component c)
        {
            if (!Net.IsClient || Net.Suppressed || c == null || !StaticIds.TryGet(c.transform, out var id)) return;
            _reconcile[id] = Time.time + ReconcileDelay;
        }

        internal static void TickClient()
        {
            if (!Net.IsClient || _reconcile.Count == 0) return;
            List<NetId> due = null;
            foreach (var kv in _reconcile) if (Time.time >= kv.Value) (due ?? (due = new List<NetId>())).Add(kv.Key);
            if (due == null) return;
            foreach (var id in due)
            {
                _reconcile.Remove(id);
                if (!_known.TryGetValue(id, out var s) || !StaticIds.TryResolve(id, out var t) || t == null) continue;
                try { if (Apply(t, s.kind, s.value)) Reconciled++; }
                catch (Exception e) { CtLog.Warn("[WorldStates] reconcile: " + e.Message); }
            }
        }

        /// <summary>Applies a host value. True if something changed.</summary>
        private static bool Apply(Transform t, WorldStateKind kind, int value)
        {
            using (InteractScope.Apply())
            {
                switch (kind)
                {
                    case WorldStateKind.Electrifier:
                    {
                        var e = t.GetComponent<ENV_Electrifier>();
                        if (e == null || e.active == (value != 0)) return false;
                        if (value != 0) e.Activate(); else e.Deactivate();
                        return true;
                    }
                    case WorldStateKind.Lamp:
                    {
                        var l = t.GetComponent<CL_Lamp>();
                        if (l == null) return false;
                        float f = value / 1000f;
                        if (Mathf.Abs(l.fadeTarget - f) < 0.0005f) return false;
                        l.FadeTo(f);
                        return true;
                    }
                    case WorldStateKind.Radio:
                        return ApplyRadio(t.GetComponent<ENV_Radio>(), value);
                    case WorldStateKind.Lockout:
                    {
                        var lo = t.GetComponent<ENV_DenizenSecurityLockout>();
                        if (lo == null || value == 0 || LockoutFinished(lo)) return false;
                        LockoutFinished(lo) = true;
                        lo.onAllEntitiesKilled?.Invoke();
                        lo._OnAllEntitiesKilled?.Invoke();
                        lo.onTargetAcquired?.Invoke(null);
                        return true;
                    }
                    case WorldStateKind.TrapDead:
                    {
                        var trap = t.GetComponent<ENV_BearTrap>();
                        if (trap == null || value == 0 || trap.dead) return false;
                        trap.Kill("", null);
                        return true;
                    }
                    case WorldStateKind.Fissure:
                        return Devices2.ApplyFissure(t.GetComponent<ENV_WarpFissure>(), value);
                    case WorldStateKind.PrinterCrafts:
                    {
                        var p = t.GetComponent<ENV_ItemPrinter>();
                        if (p == null || PrinterCrafts(p) == value) return false;
                        PrinterCrafts(p) = Mathf.Clamp(value, 0, Math.Max(p.maxCrafts, 0));
                        return true;
                    }
                    case WorldStateKind.Lift:
                        return Lifts.Apply(t, value);
                    case WorldStateKind.Hatch:
                        return Hatches.Apply(t, value);
                    case WorldStateKind.Door:
                        return Doors.Apply(t.GetComponent<UT_Door>(), value);
                    case WorldStateKind.Breakable:
                        return Breakables.Apply(t.GetComponent<UT_Damage>(), value);
                    case WorldStateKind.ButtonPresses:
                    case WorldStateKind.LeverAngle:
                    case WorldStateKind.HoldFinished:
                    case WorldStateKind.ZoneFires:
                        return InteractReplay.Queue(t, kind, value);
                }
            }
            return false;
        }

        // ---------------- radio ----------------

        /// <summary>-1 stopped; otherwise 1 + index of the current track in its station (0 = plain clip / unknown).</summary>
        internal static int RadioValue(ENV_Radio r, bool playing)
        {
            if (!playing) return -1;
            var tr = RadioTrack(r);
            int idx = (tr != null && r.radioStation != null && r.radioStation.tracks != null) ? r.radioStation.tracks.IndexOf(tr) : -1;
            return idx + 1;
        }

        private static bool ApplyRadio(ENV_Radio r, int value)
        {
            if (r == null || r.aud == null) return false;
            if (value < 0)
            {
                if (!r.aud.isPlaying) return false;
                r.Stop();
                return true;
            }
            bool changed = false;
            if (!r.aud.isPlaying) { r.Play(); changed = true; }
            int idx = value - 1;
            if (idx >= 0 && r.useRadioStation && r.radioStation != null && r.radioStation.tracks != null && idx < r.radioStation.tracks.Count)
            {
                var want = r.radioStation.tracks[idx];
                if (want != null && RadioTrack(r) != want && want.trackClip != null)
                {
                    RadioTrack(r) = want;
                    r.aud.clip = want.trackClip;
                    r.aud.Play();
                    changed = true;
                }
            }
            return changed;
        }

        public static string Describe() => $"world states known={_known.Count} changed={_changed.Count} sent={Sent} applied={Applied} reconciled={Reconciled} pending={_pending.Count}";
    }
}
