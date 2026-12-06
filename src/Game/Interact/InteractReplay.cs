using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    internal static class InteractReplay
    {
        public const float ApplyDelay = 1f;
        public const int MaxReplaysPerApply = 16;
        public const float PollInterval = 0.5f;

        private static readonly Dictionary<NetId, int> _presses = new Dictionary<NetId, int>();
        private static readonly Dictionary<NetId, (WorldStateKind kind, int value, float due)> _queue = new Dictionary<NetId, (WorldStateKind, int, float)>();
        private static readonly Dictionary<NetId, CL_HoldButton> _holds = new Dictionary<NetId, CL_HoldButton>();
        private static float _nextPoll;
        private static readonly List<(NetId id, string what, Action run, float since, uint run_)> _deferred = new List<(NetId, string, Action, float, uint)>();
        private static readonly Dictionary<ushort, float> _indexedAt = new Dictionary<ushort, float>();
        [ThreadStatic] private static bool _draining;
        public const float DeferTimeout = 120f;

        public static int Counted_, Replayed, LeversSet, HoldsFinished, Failed, Deferred, DeferredRun, DeferredDropped;

        public static void Reset()
        {
            _presses.Clear(); _queue.Clear(); _holds.Clear(); _indexedAt.Clear();
            uint run = CurrentRun;
            bool keep = Net.IsClient;
            float now = Time.realtimeSinceStartup;
            _deferred.RemoveAll(d => !keep || (d.run_ != 0 ? d.run_ != run : now - d.since > 60f));
        }

        private static uint CurrentRun => Net.IsClient && World.RunLifecycle.ClientFollowing ? World.RunLifecycle.ClientConfig?.RunId ?? 0 : 0;


        public static bool MustDefer(NetId id)
        {
            if (Net.IsHost || _draining || !id.IsStatic) return false;
            ushort key = id.LevelInstance;
            if (HasDeferred(key)) return true;
            if (!StaticIds.TryResolve(id, out var t) || t == null) return true;
            return _indexedAt.TryGetValue(key, out var at) && Time.time < at + ApplyDelay;
        }

        public static void Defer(NetId id, string what, Action run)
        {
            _deferred.Add((id, what, run, Time.realtimeSinceStartup, CurrentRun));
            Deferred++;
            CtLog.Info($"[Buttons] relayed {what} on {id} held: its level is not ready here ({_deferred.Count} waiting)");
        }

        private static bool HasDeferred(ushort levelKey)
        {
            for (int i = 0; i < _deferred.Count; i++) if (_deferred[i].id.LevelInstance == levelKey) return true;
            return false;
        }

        private static void DrainDeferred(float now)
        {
            if (_deferred.Count == 0) return;
            HashSet<ushort> blocked = null;
            for (int i = 0; i < _deferred.Count;)
            {
                var d = _deferred[i];
                ushort key = d.id.LevelInstance;
                if (blocked != null && blocked.Contains(key)) { i++; continue; }
                bool ready = StaticIds.TryResolve(d.id, out var t) && t != null && (!_indexedAt.TryGetValue(key, out var at) || now >= at + ApplyDelay);
                if (!ready)
                {
                    if (Time.realtimeSinceStartup - d.since > DeferTimeout)
                    {
                        _deferred.RemoveAt(i);
                        DeferredDropped++;
                        CtLog.Warn($"[Buttons] relayed {d.what} on {d.id} dropped: its level never became ready here");
                        continue;
                    }
                    (blocked ?? (blocked = new HashSet<ushort>())).Add(key);
                    i++;
                    continue;
                }
                _deferred.RemoveAt(i);
                _draining = true;
                try { d.run(); DeferredRun++; CtLog.Info($"[Buttons] held {d.what} on {t.name} ({d.id}) run now, {Time.realtimeSinceStartup - d.since:0.0} s late"); }
                catch (Exception e) { Failed++; CtLog.Warn($"[Buttons] held {d.what} on {d.id}: {e.Message}"); }
                finally { _draining = false; }
            }
        }


        public static void OnLevelIndexed(ushort level, Transform root)
        {
            if (!Net.Active || root == null) return;
            _indexedAt[NetId.LevelInstanceKey(level)] = Time.time;
            foreach (var hb in root.GetComponentsInChildren<CL_HoldButton>(true))
            {
                if (hb == null || Computers.IsLocalOnly(hb) || !StaticIds.TryGet(hb.transform, out var id) || !id.IsStatic) continue;
                _holds[id] = hb;
                if (hb is CL_HoldLever lv) WorldStates.Baseline(id, WorldStateKind.LeverAngle, LeverValue(lv));
                else WorldStates.Baseline(id, WorldStateKind.HoldFinished, hb.hasFinished ? 1 : 0);
            }
        }

        public static void OnLevelForgotten(ushort level)
        {
            ushort key = NetId.LevelInstanceKey(level);
            Prune(_presses, key);
            Prune(_queue, key);
            Prune(_holds, key);
            _indexedAt.Remove(key);
            _deferred.RemoveAll(d => d.id.LevelInstance == key);
        }

        private static void Prune<T>(Dictionary<NetId, T> d, ushort key)
        {
            List<NetId> rm = null;
            foreach (var id in d.Keys) if (id.LevelInstance == key) (rm ?? (rm = new List<NetId>())).Add(id);
            if (rm != null) foreach (var id in rm) d.Remove(id);
        }


        private static bool Ledgered(CL_Button b) => b != null && !Lifts.IsLiftButton(b) && !Hatches.IsSeal(b) && !Computers.IsLocalOnly(b);

        public static void Counted(NetId id, CL_Button b)
        {
            if (!id.IsStatic || !Ledgered(b)) return;
            _presses.TryGetValue(id, out int n);
            _presses[id] = ++n;
            Counted_++;
            if (Net.IsHost) WorldStates.Record(b, WorldStateKind.ButtonPresses, n);
        }

        public static int PressCount(NetId id) => _presses.TryGetValue(id, out var n) ? n : 0;


        public static bool Queue(Transform t, WorldStateKind kind, int value)
        {
            if (Net.IsHost || t == null || !StaticIds.TryGet(t, out var id)) return false;
            float due = Time.time + ApplyDelay;
            if (_queue.TryGetValue(id, out var cur)) due = Mathf.Min(due, cur.due);
            _queue[id] = (kind, value, due);
            if (kind == WorldStateKind.ZoneFires) CtLog.Info($"[Doors] host ran zone {t.name} ({id}) chains {value & 0xFFF}+{(value >> 12) & 0xFFF}x: checking in {ApplyDelay:0} s");
            return true;
        }

        public static void Tick()
        {
            if (Net.IsHost) { PollHost(); return; }
            if (!Net.IsClient) return;
            float now = Time.time;
            DrainDeferred(now);
            if (_queue.Count == 0) return;
            List<(NetId id, WorldStateKind kind, int value)> due = null;
            foreach (var kv in _queue)
                if (now >= kv.Value.due && !HasDeferred(kv.Key.LevelInstance)) (due ?? (due = new List<(NetId, WorldStateKind, int)>())).Add((kv.Key, kv.Value.kind, kv.Value.value));
            if (due == null) return;
            due.Sort((a, b) => Order(a.kind).CompareTo(Order(b.kind)));
            HashSet<ushort> touched = null;
            foreach (var e in due)
            {
                _queue.Remove(e.id);
                if (!StaticIds.TryResolve(e.id, out var t) || t == null) continue;
                try
                {
                    bool ran = false;
                    switch (e.kind)
                    {
                        case WorldStateKind.ButtonPresses: ran = CatchUpButton(e.id, t.GetComponent<CL_Button>(), e.value); break;
                        case WorldStateKind.LeverAngle: ran = CatchUpLever(e.id, t.GetComponent<CL_HoldLever>(), e.value); break;
                        case WorldStateKind.HoldFinished: ran = CatchUpHold(t.GetComponent<CL_HoldButton>(), e.value); break;
                        case WorldStateKind.ZoneFires: ran = Doors.CatchUpZone(e.id, e.value) > 0; break;
                    }
                    if (ran) (touched ?? (touched = new HashSet<ushort>())).Add(e.id.LevelInstance);
                }
                catch (Exception ex) { Failed++; CtLog.Warn($"[Buttons] catch-up {e.kind} {e.id}: {ex.Message}"); }
            }
            if (touched != null)
            {
                int n = WorldStates.Reassert(touched, ReassertAgain);
                if (n > 0) CtLog.Info($"[Buttons] after the catch-up: {n} door/device state(s) set back to the host's");
            }
        }

        public const float ReassertAgain = 8f;

        private static int Order(WorldStateKind k) =>
            k == WorldStateKind.ButtonPresses ? 0 : k == WorldStateKind.LeverAngle ? 1 : k == WorldStateKind.HoldFinished ? 2 : 3;

        private static bool CatchUpButton(NetId id, CL_Button b, int hostCount)
        {
            if (!Ledgered(b)) return false;
            int here = PressCount(id);
            int missing = hostCount - here;
            if (missing <= 0) return false;
            int ran = 0;
            using (InteractScope.Apply())
            {
                for (int i = 0; i < Math.Min(missing, MaxReplaysPerApply); i++)
                {
                    int before = Clickables.Presses(b);
                    Clickables.Cooldown(b) = false;
                    b.Interact();
                    if (Clickables.Presses(b) == before) break;
                    Counted(id, b);
                    ran++;
                }
            }
            Replayed += ran;
            if (ran < missing) Failed++;
            CtLog.Info($"[Buttons] '{b.name}' {id}: caught up {ran}/{missing} missed press(es) (host {hostCount}, here {here} -> {PressCount(id)})");
            return ran > 0;
        }

        private static bool CatchUpLever(NetId id, CL_HoldLever lv, int angle)
        {
            if (lv == null || Clickables.IsHeld(id) || lv.locked) return false;
            float cur = Clickables.CurrentAngle(lv);
            if (Mathf.Abs(cur - angle) < 2f) return false;
            using (InteractScope.Apply()) lv.ForceAngle(angle);
            LeversSet++;
            CtLog.Info($"[Buttons] lever '{lv.name}' {id}: moved {cur:0} -> {angle} deg (host's resting angle)");
            return true;
        }

        private static bool CatchUpHold(CL_HoldButton hb, int finished)
        {
            if (hb == null || hb is CL_HoldLever || finished == 0 || hb.hasFinished) return false;
            using (InteractScope.Apply())
            {
                if (hb.disableOnFinish) hb.canUse = false;
                hb.curValue = hb.maxValue;
                hb.finishEvent?.Invoke();
                hb.stopEvent?.Invoke();
                hb.hasFinished = true;
            }
            HoldsFinished++;
            CtLog.Info($"[Buttons] hold button '{hb.name}': finished on the host, finished here too");
            return true;
        }


        private static int LeverValue(CL_HoldLever lv) => Mathf.RoundToInt(Clickables.CurrentAngle(lv));

        private static void PollHost()
        {
            if (!Net.IsHost || _holds.Count == 0 || Time.time < _nextPoll) return;
            _nextPoll = Time.time + PollInterval;
            foreach (var kv in _holds)
            {
                var hb = kv.Value;
                if (hb == null) continue;
                if (hb is CL_HoldLever lv)
                {
                    if (!Clickables.IsHeld(kv.Key)) WorldStates.Record(lv, WorldStateKind.LeverAngle, LeverValue(lv));
                }
                else if (hb.hasFinished) WorldStates.Record(hb, WorldStateKind.HoldFinished, 1);
            }
        }

        public static string Describe() =>
            $"replay counted={Counted_} replayed={Replayed} levers={LeversSet} holds={HoldsFinished} failed={Failed} queued={_queue.Count} held={_deferred.Count} heldRun={DeferredRun} heldDropped={DeferredDropped} buttons={_presses.Count} holdObjs={_holds.Count}";

        public static string DevCounts(string frag)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var kv in _presses)
            {
                var b = InteractScope.Resolve<CL_Button>(kv.Key);
                if (b == null || (!string.IsNullOrEmpty(frag) && b.name.IndexOf(frag, StringComparison.OrdinalIgnoreCase) < 0)) continue;
                sb.Append($" {b.name}={kv.Value}");
            }
            return sb.Length == 0 ? "no counted presses" : sb.ToString();
        }
    }
}
