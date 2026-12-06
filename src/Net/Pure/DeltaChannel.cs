using System;
using System.Collections.Generic;

namespace ClimbTogether.Networking
{
    public sealed class DeltaChannel<TKey>
    {
        private sealed class Baseline
        {
            public byte[] Data;
            public ushort Seq;
            public bool HasSeq;
        }

        private struct SentItem { public TKey Key; public byte[] Data; }

        private sealed class Slot
        {
            public ushort Seq;
            public bool InUse;
            public readonly List<SentItem> Items = new List<SentItem>(8);
        }

        public const int RingSize = 256;

        private readonly Slot[] _ring = new Slot[RingSize];
        private readonly Dictionary<TKey, Baseline> _baselines = new Dictionary<TKey, Baseline>();
        private ushort _nextSeq;
        private Slot _open;

        public DeltaChannel() { for (int i = 0; i < RingSize; i++) _ring[i] = new Slot(); }

        public ushort NextSeq => _nextSeq;
        public int InFlight { get; private set; }
        public long PacketsAcked { get; private set; }
        public long PacketsLost { get; private set; }
        public int TrackedKeys => _baselines.Count;

        public bool IsUpToDate(TKey key, byte[] current)
        {
            if (current == null) return true;
            return _baselines.TryGetValue(key, out var b) && b.Data != null && new ReadOnlySpan<byte>(b.Data).SequenceEqual(current);
        }

        public bool TryGetBaseline(TKey key, out byte[] data)
        {
            data = null;
            if (!_baselines.TryGetValue(key, out var b) || b.Data == null) return false;
            data = b.Data; return true;
        }

        public ushort BeginPacket()
        {
            if (_open != null) EndPacket();
            var slot = _ring[_nextSeq % RingSize];
            if (slot.InUse) { PacketsLost++; InFlight--; }
            slot.Items.Clear();
            slot.Seq = _nextSeq;
            slot.InUse = true;
            InFlight++;
            _open = slot;
            return _nextSeq++;
        }

        public void Add(TKey key, byte[] data)
        {
            if (_open == null) throw new InvalidOperationException("BeginPacket first");
            if (!_baselines.ContainsKey(key)) _baselines[key] = new Baseline();
            _open.Items.Add(new SentItem { Key = key, Data = data });
        }

        public void EndPacket()
        {
            if (_open == null) return;
            if (_open.Items.Count == 0) { _open.InUse = false; InFlight--; }
            _open = null;
        }

        public int OnAck(ushort latest, uint mask)
        {
            int n = Promote(latest);
            for (int i = 0; i < AckWindow.HistoryBits; i++)
                if ((mask & (1u << i)) != 0) n += Promote((ushort)(latest - 1 - i));
            return n;
        }

        private int Promote(ushort seq)
        {
            var slot = _ring[seq % RingSize];
            if (!slot.InUse || slot.Seq != seq || slot == _open) return 0;
            int n = 0;
            foreach (var it in slot.Items)
            {
                if (!_baselines.TryGetValue(it.Key, out var b)) continue;
                if (b.HasSeq && !SeqMath.Newer(seq, b.Seq)) continue;
                b.Data = it.Data; b.Seq = seq; b.HasSeq = true;
                n++;
            }
            slot.InUse = false; slot.Items.Clear();
            InFlight--; PacketsAcked++;
            return n;
        }

        public void SetBaseline(TKey key, byte[] data)
        {
            if (!_baselines.TryGetValue(key, out var b)) _baselines[key] = b = new Baseline();
            b.Data = data; b.Seq = (ushort)(_nextSeq - 1); b.HasSeq = true;
        }

        public void Forget(TKey key)
        {
            if (!_baselines.TryGetValue(key, out var b)) return;
            b.Data = null; b.Seq = (ushort)(_nextSeq - 1); b.HasSeq = true;
        }

        public void Remove(TKey key) => _baselines.Remove(key);

        public void ResetBaselines()
        {
            _baselines.Clear();
            foreach (var s in _ring) { s.InUse = false; s.Items.Clear(); }
            _open = null;
            InFlight = 0;
        }
    }
}
