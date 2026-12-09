using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    public static class WorldStates
    {
        public const float ReconcileDelay = 3f;

        internal static readonly AccessTools.FieldRef<ENV_DenizenSecurityLockout, bool> LockoutFinished = AccessTools.FieldRefAccess<ENV_DenizenSecurityLockout, bool>("hasFinished");
        internal static readonly AccessTools.FieldRef<ENV_Radio, ENV_RadioStation.RadioTrack> RadioTrack = AccessTools.FieldRefAccess<ENV_Radio, ENV_RadioStation.RadioTrack>("currentTrack");
        internal static readonly AccessTools.FieldRef<ENV_ItemPrinter, int> PrinterCrafts = AccessTools.FieldRefAccess<ENV_ItemPrinter, int>("curCrafts");

        private static readonly Dictionary<(NetId id, WorldStateKind kind), int> _known = new Dictionary<(NetId, WorldStateKind), int>();
        private static readonly HashSet<(NetId id, WorldStateKind kind)> _changed = new HashSet<(NetId, WorldStateKind)>();
        private static readonly HashSet<(NetId id, WorldStateKind kind)> _dirty = new HashSet<(NetId, WorldStateKind)>();
        private static readonly Dictionary<(NetId id, WorldStateKind kind), int> _pending = new Dictionary<(NetId, WorldStateKind), int>();
        private static readonly Dictionary<NetId, float> _reconcile = new Dictionary<NetId, float>();
        private static readonly WorldStateKind[] AllKinds = (WorldStateKind[])Enum.GetValues(typeof(WorldStateKind));

        public static int Sent, Applied, Reconciled;

        public static void Init()
        {
            Net.On<WorldStateBatch>(OnBatch);
        }

        public static void Reset() { _known.Clear(); _changed.Clear(); _dirty.Clear(); _pending.Clear(); _reconcile.Clear(); }


        public static void OnLevelIndexed(ushort level, Transform root)
        {
            if (!Net.Active || root == null) return;
            foreach (var e in root.GetComponentsInChildren<ENV_Electrifier>(true))
                if (StaticIds.TryGet(e.transform, out var id) && !_known.ContainsKey((id, WorldStateKind.Electrifier))) _known[(id, WorldStateKind.Electrifier)] = e.active ? 1 : 0;
            ApplyPending();
        }

        public static void OnLevelForgotten(ushort level)
        {
            ushort key = NetId.LevelInstanceKey(level);
            List<(NetId, WorldStateKind)> rm = null;
            foreach (var k in _known.Keys) if (k.id.LevelInstance == key) (rm ?? (rm = new List<(NetId, WorldStateKind)>())).Add(k);
            if (rm != null) foreach (var k in rm) { _known.Remove(k); _changed.Remove(k); _dirty.Remove(k); _reconcile.Remove(k.Item1); }
            rm = null;
            foreach (var k in _pending.Keys) if (k.id.LevelInstance == key) (rm ?? (rm = new List<(NetId, WorldStateKind)>())).Add(k);
            if (rm != null) foreach (var k in rm) _pending.Remove(k);
        }

        public static void Baseline(NetId id, WorldStateKind kind, int value)
        {
            if (id.IsStatic && !_known.ContainsKey((id, kind))) _known[(id, kind)] = value;
        }


        public static void Record(Component c, WorldStateKind kind, int value)
        {
            if (!Net.IsHost || c == null || !StaticIds.TryGet(c.transform, out var id) || !id.IsStatic) return;
            var key = (id, kind);
            if (_known.TryGetValue(key, out var cur) && cur == value) return;
            _known[key] = value;
            _changed.Add(key);
            _dirty.Add(key);
        }

        internal static void TickHost()
        {
            if (!Net.IsHost || _dirty.Count == 0) return;
            var list = new List<WorldStateEntry>(_dirty.Count);
            foreach (var k in _dirty)
                if (_known.TryGetValue(k, out var v)) list.Add(new WorldStateEntry { Id = k.id, Kind = k.kind, Value = v });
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

        internal static void SendLevel(byte peer, ushort level)
        {
            ushort key = NetId.LevelInstanceKey(level);
            var list = new List<WorldStateEntry>();
            foreach (var k in _changed)
                if (k.id.LevelInstance == key && _known.TryGetValue(k, out var v)) list.Add(new WorldStateEntry { Id = k.id, Kind = k.kind, Value = v });
            if (list.Count > 0) SendChunks(list, Target.ToPeer(peer));
        }

        internal static void WriteAll(BitWriter w)
        {
            var list = new List<WorldStateEntry>();
            foreach (var k in _changed)
                if (_known.TryGetValue(k, out var v)) list.Add(new WorldStateEntry { Id = k.id, Kind = k.kind, Value = v });
            int chunks = (list.Count + WorldStateBatch.MaxEntries - 1) / WorldStateBatch.MaxEntries;
            w.WriteVarUInt((uint)chunks);
            for (int i = 0; i < chunks; i++)
            {
                int start = i * WorldStateBatch.MaxEntries;
                new WorldStateBatch { Entries = list.GetRange(start, Math.Min(WorldStateBatch.MaxEntries, list.Count - start)).ToArray() }.Write(w);
            }
        }

        internal static void ReadAll(BitReader r)
        {
            uint chunks = r.ReadVarUInt();
            if (chunks > 256) { r.MarkOverflow(); return; }
            for (uint i = 0; i < chunks && !r.Overflow; i++)
            {
                var b = default(WorldStateBatch);
                b.Read(r);
                if (r.Overflow || b.Entries == null) return;
                foreach (var e in b.Entries) _pending[(e.Id, e.Kind)] = e.Value;
            }
            ApplyPending();
        }


        private static void OnBatch(WorldStateBatch m, MessageContext ctx)
        {
            if (!ctx.FromHost || Net.IsHost || m.Entries == null) return;
            foreach (var e in m.Entries) _pending[(e.Id, e.Kind)] = e.Value;
            ApplyPending();
        }

        private static void ApplyPending()
        {
            if (Net.IsHost || _pending.Count == 0) return;
            List<(NetId, WorldStateKind)> done = null;
            foreach (var kv in _pending)
            {
                if (!StaticIds.TryResolve(kv.Key.id, out var t) || t == null) continue;
                try { ApplyReceived(kv.Key, kv.Value, t); }
                catch (Exception e) { CtLog.Warn($"[WorldStates] apply {kv.Key.id}: {e.Message}"); }
                (done ?? (done = new List<(NetId, WorldStateKind)>())).Add(kv.Key);
            }
            if (done != null) foreach (var k in done) _pending.Remove(k);
        }

        private static void ApplyReceived((NetId id, WorldStateKind kind) key, int value, Transform t)
        {
            _known[key] = value;
            _reconcile.Remove(key.id);
            if (Apply(t, key.kind, value)) Applied++;
        }

        internal static int Reassert(ICollection<ushort> levelKeys, float again)
        {
            if (Net.IsHost || levelKeys == null || levelKeys.Count == 0) return 0;
            int n = 0;
            foreach (var kv in _known)
            {
                var k = kv.Key.kind;
                if ((k != WorldStateKind.Door && k != WorldStateKind.Hatch && k != WorldStateKind.Electrifier) || !levelKeys.Contains(kv.Key.id.LevelInstance)) continue;
                if (!StaticIds.TryResolve(kv.Key.id, out var t) || t == null) continue;
                try { if (Apply(t, k, kv.Value)) { n++; Reconciled++; } }
                catch (Exception e) { CtLog.Warn("[WorldStates] reassert: " + e.Message); }
                if (again > 0f) _reconcile[kv.Key.id] = Time.time + again;
            }
            return n;
        }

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
                if (!StaticIds.TryResolve(id, out var t) || t == null) continue;
                foreach (var kind in AllKinds)
                {
                    if (!_known.TryGetValue((id, kind), out var v)) continue;
                    try { if (Apply(t, kind, v)) Reconciled++; }
                    catch (Exception e) { CtLog.Warn("[WorldStates] reconcile: " + e.Message); }
                }
            }
        }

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
                        return WorldDevices.ApplyFissure(t.GetComponent<ENV_WarpFissure>(), value);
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
