using System;
using System.Collections.Generic;

namespace ClimbTogether.Networking
{
    public sealed class PendingStore<TKey>
    {
        public struct Entry
        {
            public byte[] Data;
            public double Time;
            public ushort Epoch;
            public double Arrival;
        }

        private readonly Dictionary<TKey, Entry> _map = new Dictionary<TKey, Entry>();
        private readonly List<TKey> _tmp = new List<TKey>();

        public int Capacity;
        public double Ttl;

        public PendingStore(int capacity = 4096, double ttlSeconds = 10) { Capacity = capacity; Ttl = ttlSeconds; }

        public int Count => _map.Count;
        public bool Contains(TKey key) => _map.ContainsKey(key);

        public bool Put(TKey key, byte[] data, double time, ushort epoch, double now)
        {
            if (_map.TryGetValue(key, out var old))
            {
                if (old.Epoch == epoch ? old.Time > time : SeqMath.Newer(old.Epoch, epoch)) return false;
            }
            _map[key] = new Entry { Data = data, Time = time, Epoch = epoch, Arrival = now };
            if (_map.Count > Capacity) EvictOldest();
            return true;
        }

        private void EvictOldest()
        {
            bool found = false; TKey oldestKey = default; double oldest = double.MaxValue;
            foreach (var kv in _map)
                if (kv.Value.Arrival < oldest) { oldest = kv.Value.Arrival; oldestKey = kv.Key; found = true; }
            if (found) _map.Remove(oldestKey);
        }

        public bool TryTake(TKey key, out Entry e)
        {
            if (!_map.TryGetValue(key, out e)) return false;
            _map.Remove(key);
            return true;
        }

        public bool Remove(TKey key) => _map.Remove(key);

        public int Expire(double now) => RemoveWhere((k, e) => now - e.Arrival > Ttl);

        public int RemoveWhere(Func<TKey, Entry, bool> predicate)
        {
            _tmp.Clear();
            foreach (var kv in _map) if (predicate(kv.Key, kv.Value)) _tmp.Add(kv.Key);
            foreach (var k in _tmp) _map.Remove(k);
            return _tmp.Count;
        }

        public void Clear() => _map.Clear();
    }

    public sealed class AuthorityTable
    {
        public struct Record { public byte Peer; public ushort Epoch; }

        private readonly Dictionary<NetId, Record> _recs = new Dictionary<NetId, Record>();
        private readonly List<NetId> _tmp = new List<NetId>();

        public int Count => _recs.Count;
        public IEnumerable<KeyValuePair<NetId, Record>> All => _recs;

        public bool TryGet(NetId id, out Record r) => _recs.TryGetValue(id, out r);
        public ushort EpochOf(NetId id) => _recs.TryGetValue(id, out var r) ? r.Epoch : (ushort)0;

        public Record Ensure(NetId id, byte peer)
        {
            if (!_recs.TryGetValue(id, out var r)) { r = new Record { Peer = peer, Epoch = 0 }; _recs[id] = r; }
            return r;
        }

        public ushort Bump(NetId id, byte peer)
        {
            ushort e = _recs.TryGetValue(id, out var r) ? (ushort)(r.Epoch + 1) : (ushort)1;
            _recs[id] = new Record { Peer = peer, Epoch = e };
            return e;
        }

        public bool Apply(NetId id, byte peer, ushort epoch)
        {
            if (_recs.TryGetValue(id, out var r) && !SeqMath.Newer(epoch, r.Epoch)) return false;
            _recs[id] = new Record { Peer = peer, Epoch = epoch };
            return true;
        }

        public bool Set(NetId id, byte peer, ushort epoch)
        {
            if (_recs.TryGetValue(id, out var r) && r.Peer == peer && r.Epoch == epoch) return false;
            _recs[id] = new Record { Peer = peer, Epoch = epoch };
            return true;
        }

        public bool IsCurrent(NetId id, byte sender, ushort epoch)
            => _recs.TryGetValue(id, out var r) && r.Peer == sender && r.Epoch == epoch;

        public bool IsStale(NetId id, ushort epoch)
            => _recs.TryGetValue(id, out var r) && SeqMath.Newer(r.Epoch, epoch);

        public bool Remove(NetId id) => _recs.Remove(id);
        public void Clear() => _recs.Clear();

        public List<NetId> OwnedBy(byte peer)
        {
            var list = new List<NetId>();
            foreach (var kv in _recs) if (kv.Value.Peer == peer) list.Add(kv.Key);
            return list;
        }

        public int RemoveWhere(Func<NetId, Record, bool> predicate)
        {
            _tmp.Clear();
            foreach (var kv in _recs) if (predicate(kv.Key, kv.Value)) _tmp.Add(kv.Key);
            foreach (var k in _tmp) _recs.Remove(k);
            return _tmp.Count;
        }
    }

    public sealed class RateCounter
    {
        private long _window;
        private double _windowStart = double.NaN;

        public long Total { get; private set; }
        public float PerSecond { get; private set; }

        public void Add(long n = 1) { Total += n; _window += n; }

        public void Update(double now)
        {
            if (double.IsNaN(_windowStart) || now < _windowStart) { _windowStart = now; _window = 0; return; }
            double span = now - _windowStart;
            if (span < 1.0) return;
            PerSecond = (float)(_window / span);
            _window = 0; _windowStart = now;
        }

        public void Reset() { _window = 0; _windowStart = double.NaN; Total = 0; PerSecond = 0; }
    }
}
