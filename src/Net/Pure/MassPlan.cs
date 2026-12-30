using System;
using System.Collections.Generic;

namespace ClimbTogether.Networking
{
    public enum MassCmd : byte { SetSpeed, SetSpeedMult, SetActive, SetRubberband, SetVisual, SetIncrease, AdjustSpeed, Raise, SetHeight, MoveToHeight, ResetAffectors, SetObjectActive, PushAway, SetLevelMult }

    [Flags]
    public enum MassEventFlags : byte { None = 0, Enter = 1, Exit = 2, Paired = 4, Trap = 8, Shortcut = 16 }

    public enum MassPath : byte { OffPath, NotYet, Beyond, BeyondOnSameBranch }

    public struct MassCall
    {
        public MassCmd Cmd;
        public float Value;
        public ushort Level;

        public MassCall(MassCmd cmd, float value, ushort level = 0) { Cmd = cmd; Value = value; Level = level; }

        public bool IsState => Cmd == MassCmd.SetActive || Cmd == MassCmd.SetObjectActive || Cmd == MassCmd.SetSpeedMult || Cmd == MassCmd.SetRubberband;
        public bool IsAdditive => Cmd == MassCmd.AdjustSpeed || Cmd == MassCmd.Raise;
        public bool IsHeight => Cmd == MassCmd.SetHeight || Cmd == MassCmd.MoveToHeight;
        public override string ToString() => $"{Cmd}({Value:0.##})";
    }

    public struct MassSource : IEquatable<MassSource>
    {
        public uint Id;
        public ushort Level;

        public MassSource(uint id, ushort level) { Id = id; Level = level; }

        public bool Equals(MassSource o) => Id == o.Id && Level == o.Level;
        public override bool Equals(object obj) => obj is MassSource o && Equals(o);
        public override int GetHashCode() => (int)(Id * 397u) ^ Level;
        public override string ToString() => $"{Level}/{Id}";
    }

    public interface IMassWorld
    {
        IReadOnlyList<byte> Present { get; }
        MassPath PathOf(MassSource source, byte peer);
        bool StandsIn(MassSource source, byte peer);
        float Height { get; }
        float Speed { get; }
        float LevelMult(ushort level);
        void Do(MassCall call);
        void Log(string text);
    }

    public sealed class MassPlan
    {
        private const int MaxRecords = 96;

        private sealed class Record
        {
            public long Seq;
            public MassSource Source;
            public int Variant;
            public MassCall[] Calls;
            public bool Session, Threat, Shelter, Pending, Applied, Owed;
            public readonly HashSet<byte> Passed = new HashSet<byte>();
            public readonly HashSet<byte> Reported = new HashSet<byte>();
        }

        private sealed class Zone
        {
            public long Seq;
            public MassSource Source;
            public MassCall[] Slow, Restore;
            public readonly HashSet<byte> Inside = new HashSet<byte>();
        }

        private sealed class Trap
        {
            public MassSource Source;
            public MassCall[] Calls;
            public bool Fired;
            public readonly HashSet<byte> Inside = new HashSet<byte>();
        }

        private readonly IMassWorld _world;
        private readonly List<Record> _records = new List<Record>();
        private readonly Dictionary<MassSource, Zone> _zones = new Dictionary<MassSource, Zone>();
        private readonly Dictionary<MassSource, Trap> _traps = new Dictionary<MassSource, Trap>();
        private readonly List<byte> _present = new List<byte>();
        private readonly List<byte> _awaited = new List<byte>();
        private readonly HashSet<byte> _sheltered = new HashSet<byte>();
        private readonly List<MassSource> _gone = new List<MassSource>();
        private long _seq;

        public MassPlan(IMassWorld world) { _world = world; }

        public bool Active { get; private set; } = true;
        public bool Object { get; private set; } = true;
        public bool Rubberband { get; private set; } = true;
        public float BaseSpeedMult { get; private set; } = 1f;
        public int Pendings { get { int n = 0; foreach (var r in _records) if (r.Pending) n++; return n; } }

        public IReadOnlyCollection<byte> Sheltered => _sheltered;
        public bool IsSheltered(byte peer) => _sheltered.Contains(peer);

        public float SpeedMult
        {
            get
            {
                float m = BaseSpeedMult;
                foreach (var z in _zones.Values)
                    if (Occupied(z))
                        foreach (var c in z.Slow) if (c.Cmd == MassCmd.SetSpeedMult && c.Value < m) m = c.Value;
                return m;
            }
        }

        public float LevelMult(ushort level, float own)
        {
            foreach (var z in _zones.Values)
                if (Occupied(z))
                    foreach (var c in z.Slow) if (c.Cmd == MassCmd.SetLevelMult && c.Level == level && c.Value < own) own = c.Value;
            return own;
        }

        public void Reset(bool active = true, bool obj = true, bool rubberband = true, float speedMult = 1f)
        {
            Active = active; Object = obj; Rubberband = rubberband; BaseSpeedMult = speedMult;
            ForgetWorld();
        }

        public void ForgetWorld()
        {
            _records.Clear(); _zones.Clear(); _traps.Clear(); _sheltered.Clear();
        }

        public void Forget(byte peer)
        {
            foreach (var r in _records) { r.Passed.Remove(peer); r.Reported.Remove(peer); }
            foreach (var z in _zones.Values) z.Inside.Remove(peer);
            foreach (var t in _traps.Values) t.Inside.Remove(peer);
            _sheltered.Remove(peer);
        }

        public void TakePlaceOf(byte peer, byte from)
        {
            Refresh();
            foreach (var r in _records)
            {
                if (r.Session) continue;
                if (Past(r, from)) r.Passed.Add(peer); else r.Passed.Remove(peer);
                r.Reported.Remove(peer);
            }
        }

        public static bool Relieves(MassCall[] calls, IMassWorld world, bool active, float speedMult, bool rubberband)
        {
            bool stops = false, harder = false;
            foreach (var c in calls)
            {
                switch (c.Cmd)
                {
                    case MassCmd.SetActive:
                    case MassCmd.SetObjectActive:
                        if (c.Value > 0.5f) return false;
                        stops = true;
                        break;
                    case MassCmd.SetSpeedMult:
                        if (c.Value <= 0.01f) stops = true; else harder |= c.Value > speedMult + 0.001f;
                        break;
                    case MassCmd.SetLevelMult:
                        if (c.Value <= 0.01f) stops = true; else harder |= c.Value > world.LevelMult(c.Level) + 0.001f;
                        break;
                    case MassCmd.SetRubberband: harder |= c.Value > 0.5f && !rubberband; break;
                    case MassCmd.SetSpeed: harder |= c.Value > world.Speed + 0.001f; break;
                    case MassCmd.SetIncrease: harder |= c.Value > 1f; break;
                    case MassCmd.AdjustSpeed:
                    case MassCmd.Raise: harder |= c.Value > 0f; break;
                    case MassCmd.SetHeight:
                    case MassCmd.MoveToHeight: harder |= c.Value > world.Height; break;
                }
            }
            return stops || !harder;
        }

        public bool Relieves(MassCall[] calls) => Relieves(calls, _world, Active, SpeedMult, Rubberband);

        public void Session(MassCall call)
        {
            Execute(call);
            if (!call.IsState) return;
            int variant = (int)call.Cmd;
            _records.RemoveAll(x => x.Session && x.Variant == variant);
            _records.Add(new Record { Seq = ++_seq, Variant = variant, Session = true, Applied = true, Calls = new[] { call } });
        }

        public void OnEvent(byte peer, MassSource source, MassEventFlags flags, MassCall[] calls)
        {
            Refresh();
            if (!_present.Contains(peer)) { _world.Log($"mass event {source} [{Text(calls)}] from #{peer} ignored: not alive in the world"); return; }
            if ((flags & MassEventFlags.Trap) != 0) { if (!OnTrap(peer, source, flags, calls)) return; }
            else if ((flags & MassEventFlags.Paired) != 0 && (flags & (MassEventFlags.Enter | MassEventFlags.Exit)) != 0) { OnZone(peer, source, flags, calls); return; }
            if (calls.Length == 0) return;

            int variant = VariantOf(flags, calls);
            var r = _records.Find(x => !x.Session && x.Variant == variant && x.Source.Equals(source));
            bool known = r != null;
            if (!known)
            {
                r = new Record { Seq = ++_seq, Source = source, Variant = variant };
                _records.Add(r);
                Trim();
            }
            r.Calls = calls;
            bool early = r.Passed.Contains(peer) && r.Reported.Add(peer) && r.Applied && r.Threat;
            r.Passed.Add(peer);
            r.Reported.Add(peer);

            if (Relieves(calls))
            {
                if (r.Shelter || (flags & MassEventFlags.Shortcut) != 0 || IsSheltered(peer) || !OnePath(source, peer))
                {
                    if (r.Pending || !r.Applied) Wait(r, peer, threat: false, shelter: true);
                    return;
                }
                Run(r, $"from #{peer}", again: r.Applied);
                r.Applied = true;
                r.Owed = false;
                return;
            }
            if (early) return;
            if (r.Applied && !r.Pending && r.Threat)
            {
                if (AllPast(r)) Fire(r, $"again from #{peer}");
                return;
            }
            Wait(r, peer, threat: true, shelter: false);
            Tick();
        }

        private void Wait(Record r, byte peer, bool threat, bool shelter)
        {
            if (!r.Pending) _world.Log($"mass event {r.Source} [{Text(r.Calls)}] from #{peer} waits for every living player{(shelter ? " (a shortcut)" : "")}");
            r.Pending = true; r.Threat = threat; r.Shelter = shelter;
            Refresh();
        }

        private void OnZone(byte peer, MassSource source, MassEventFlags flags, MassCall[] calls)
        {
            _zones.TryGetValue(source, out var z);
            if ((flags & MassEventFlags.Enter) != 0)
            {
                if (z == null) _zones[source] = z = new Zone { Seq = ++_seq, Source = source };
                z.Slow = calls;
                if (z.Inside.Add(peer) && z.Inside.Count == 1) _world.Log($"mass slowed by zone {source} [{Text(calls)}] while anyone is inside (#{peer})");
                return;
            }
            if (z == null) _zones[source] = z = new Zone { Seq = ++_seq, Source = source, Slow = new MassCall[0] };
            z.Inside.Remove(peer);
            z.Restore = calls;
            SettleZones();
        }

        private bool OnTrap(byte peer, MassSource source, MassEventFlags flags, MassCall[] calls)
        {
            if (!_traps.TryGetValue(source, out var t)) _traps[source] = t = new Trap { Source = source };
            if ((flags & MassEventFlags.Exit) != 0)
            {
                bool fired = t.Fired;
                t.Inside.Remove(peer);
                SettleTraps();
                return fired;
            }
            if ((flags & MassEventFlags.Enter) != 0 && t.Inside.Add(peer)) _world.Log($"mass trap {source}: #{peer} is inside");
            if (calls.Length > 0 && t.Inside.Contains(peer)) t.Calls = calls;
            SettleTraps();
            return false;
        }

        public void Tick()
        {
            Refresh();
            SettleZones();
            SettleTraps();
            for (int guard = 0; guard < MaxRecords; guard++)
            {
                Record next = null;
                foreach (var r in _records) if (r.Pending && (next == null || r.Seq < next.Seq) && AllPast(r)) next = r;
                if (next == null) break;
                Fire(next, "every living player is past it");
                Refresh();
            }
            foreach (var r in _records)
                if (r.Owed && AllPast(r)) { r.Owed = false; Run(r, "every living player is past it, applied again", again: true); }
        }

        public void TakeAll(byte from)
        {
            Refresh();
            var due = _records.FindAll(r => r.Pending && r.Passed.Contains(from));
            due.Sort((a, b) => a.Seq.CompareTo(b.Seq));
            foreach (var r in due) Run(r, $"the whole team follows #{from}", again: false);
            ForgetWorld();
        }

        public void Project(byte peer, out bool active, out bool obj, out float speedMult)
        {
            Refresh();
            active = Active; obj = Object; speedMult = BaseSpeedMult;
            Record first = null;
            foreach (var r in _records) if (r.Pending && Past(r, peer) && (first == null || r.Seq < first.Seq)) first = r;
            if (first == null) return;
            foreach (var r in Ordered(first.Seq - 1))
            {
                if (!r.Session && !Past(r, peer)) continue;
                foreach (var c in r.Calls)
                {
                    if (c.Cmd == MassCmd.SetActive) active = c.Value > 0.5f;
                    else if (c.Cmd == MassCmd.SetObjectActive) obj = c.Value > 0.5f;
                    else if (c.Cmd == MassCmd.SetSpeedMult) speedMult = c.Value;
                }
            }
        }

        private void Refresh()
        {
            _present.Clear();
            var now = _world.Present;
            for (int i = 0; i < now.Count; i++) _present.Add(now[i]);
            _sheltered.Clear();
            foreach (var r in _records)
            {
                if (!r.Pending || !r.Shelter) continue;
                foreach (byte p in _present)
                {
                    var path = _world.PathOf(r.Source, p);
                    if (r.Passed.Contains(p) && path != MassPath.OffPath && path != MassPath.BeyondOnSameBranch) _sheltered.Add(p);
                }
            }
            _awaited.Clear();
            foreach (byte p in _present) if (!_sheltered.Contains(p)) _awaited.Add(p);
        }

        private bool Past(Record r, byte peer)
        {
            if (r.Session || r.Passed.Contains(peer)) return true;
            var path = _world.PathOf(r.Source, peer);
            return path == MassPath.Beyond || path == MassPath.BeyondOnSameBranch;
        }

        private bool AllPast(Record r)
        {
            if (r.Session) return true;
            var who = r.Shelter ? _present : _awaited;
            if (who.Count == 0) return false;
            foreach (byte p in who)
            {
                if (r.Shelter && _sheltered.Contains(p)) continue;
                if (Past(r, p)) continue;
                if (r.Pending && _world.StandsIn(r.Source, p)) { r.Passed.Add(p); continue; }
                return false;
            }
            return true;
        }

        private bool OnePath(MassSource source, byte issuer)
        {
            foreach (byte p in _present)
                if (p != issuer && !_sheltered.Contains(p) && _world.PathOf(source, p) == MassPath.OffPath) return false;
            return true;
        }

        private void Fire(Record r, string why)
        {
            bool again = r.Applied;
            r.Pending = false;
            r.Applied = true;
            r.Owed = false;
            foreach (byte p in _awaited) r.Passed.Add(p);
            Run(r, why, again);
            Replay(r.Seq);
        }

        private void Replay(long after)
        {
            foreach (var r in Ordered(after))
            {
                if (!r.Applied || r.Pending) continue;
                if (!AllPast(r)) { if (!r.Threat) r.Owed = true; continue; }
                foreach (var c in r.Calls)
                    if (c.IsState || c.Cmd == MassCmd.SetSpeed || c.Cmd == MassCmd.SetLevelMult || (!r.Threat && c.IsHeight && c.Value < _world.Height)) Execute(c);
            }
        }

        private List<Record> Ordered(long after)
        {
            var list = _records.FindAll(x => x.Seq > after);
            list.Sort((a, b) => a.Seq.CompareTo(b.Seq));
            return list;
        }

        private void Run(Record r, string why, bool again)
        {
            _world.Log($"mass event {r.Source} [{Text(r.Calls)}] applied: {why}");
            foreach (var c in r.Calls) if (!again || !c.IsAdditive) Execute(c);
        }

        private void Execute(MassCall c)
        {
            switch (c.Cmd)
            {
                case MassCmd.SetActive: Active = c.Value > 0.5f; break;
                case MassCmd.SetObjectActive: Object = c.Value > 0.5f; break;
                case MassCmd.SetRubberband: Rubberband = c.Value > 0.5f; break;
                case MassCmd.SetSpeedMult: BaseSpeedMult = Math.Max(0f, Math.Min(100f, c.Value)); break;
                default: _world.Do(c); break;
            }
        }

        private bool Gone(MassSource source, byte peer)
        {
            var path = _world.PathOf(source, peer);
            return path == MassPath.OffPath || (path != MassPath.NotYet && !_world.StandsIn(source, peer));
        }

        private bool Occupied(Zone z)
        {
            foreach (byte p in z.Inside) if (_awaited.Contains(p)) return true;
            return false;
        }

        private void SettleZones()
        {
            _gone.Clear();
            foreach (var z in _zones.Values)
            {
                z.Inside.RemoveWhere(p => !_present.Contains(p) || Gone(z.Source, p));
                if (z.Inside.Count == 0) _gone.Add(z.Source);
            }
            foreach (var s in _gone.ToArray())
            {
                var z = _zones[s];
                _zones.Remove(s);
                if (z.Restore == null) { _world.Log($"mass zone {s}: nobody alive is inside"); continue; }
                _world.Log($"mass zone {s} [{Text(z.Restore)}]: the last player left");
                foreach (var c in z.Restore) Execute(c);
                Replay(z.Seq);
            }
        }

        private void SettleTraps()
        {
            _gone.Clear();
            foreach (var t in _traps.Values)
            {
                t.Inside.RemoveWhere(p => !_present.Contains(p));
                if (t.Inside.Count == 0) { _gone.Add(t.Source); continue; }
                if (t.Fired || t.Calls == null || _awaited.Count == 0 || !_awaited.TrueForAll(t.Inside.Contains)) continue;
                t.Fired = true;
                _world.Log($"mass trap {t.Source} [{Text(t.Calls)}]: every living player is inside");
                foreach (var c in t.Calls) Execute(c);
            }
            foreach (var s in _gone) _traps.Remove(s);
        }

        private void Trim()
        {
            while (_records.Count > MaxRecords)
            {
                int i = _records.FindIndex(x => !x.Pending && !x.Session);
                _records.RemoveAt(i >= 0 ? i : 0);
            }
        }

        private static int VariantOf(MassEventFlags flags, MassCall[] calls)
        {
            int h = 1000 + (int)(flags & (MassEventFlags.Enter | MassEventFlags.Exit));
            foreach (var c in calls) h = h * 31 + (int)c.Cmd + 1;
            return h;
        }

        private static string Text(MassCall[] calls) => string.Join("; ", calls);

        public string Describe()
        {
            var sb = new System.Text.StringBuilder();
            sb.Append($"active {Active} object {Object} speedMult {SpeedMult:0.##} (base {BaseSpeedMult:0.##}) rubber {Rubberband}");
            foreach (var r in _records) if (r.Pending) sb.Append($" | waits {r.Source} [{Text(r.Calls)}] passed {string.Join(",", r.Passed)}{(r.Shelter ? " shortcut" : "")}");
            foreach (var z in _zones.Values) sb.Append($" | zone {z.Source} inside {string.Join(",", z.Inside)}");
            foreach (var t in _traps.Values) sb.Append($" | trap {t.Source} inside {string.Join(",", t.Inside)}{(t.Fired ? " fired" : "")}");
            if (_sheltered.Count > 0) sb.Append($" | sheltered {string.Join(",", _sheltered)}");
            return sb.ToString();
        }
    }
}
