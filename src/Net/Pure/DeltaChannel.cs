using System;
using System.Collections.Generic;

namespace ClimbTogether.Networking
{
    /// <summary>
    /// Sender side of object-granularity delta replication towards ONE receiver.
    /// <list type="bullet">
    /// <item>Every unreliable packet gets a sequence number; the objects (key + exact bytes) it carried are remembered
    /// in a 256-slot ring until the packet is acknowledged or its slot is reused (= lost).</item>
    /// <item>When an ack arrives, each object in the acked packet is promoted to the receiver's "acknowledged
    /// baseline" if that packet is newer than the current baseline.</item>
    /// <item><see cref="IsUpToDate"/> = the current bytes equal the acknowledged baseline, so nothing needs sending.</item>
    /// </list>
    /// Only keys that were sent at least once (or given a baseline) are tracked; <see cref="Remove"/> drops a key for
    /// good (late acks do not resurrect it). Pure C#: unit tested.
    /// </summary>
    public sealed class DeltaChannel<TKey>
    {
        private sealed class Baseline
        {
            public byte[] Data;   // null = receiver has nothing we can rely on
            public ushort Seq;    // packet sequence the Data came from (wrap-aware)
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

        /// <summary>Sequence the next packet will get.</summary>
        public ushort NextSeq => _nextSeq;
        /// <summary>Packets sent and not yet acked or lost.</summary>
        public int InFlight { get; private set; }
        public long PacketsAcked { get; private set; }
        /// <summary>Packets whose ring slot was reused before an ack came (treated as lost).</summary>
        public long PacketsLost { get; private set; }
        public int TrackedKeys => _baselines.Count;

        /// <summary>True when <paramref name="current"/> equals what the receiver acknowledged for this key.</summary>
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

        /// <summary>Opens a new packet and returns its sequence.</summary>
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

        /// <summary>Records that the open packet carries <paramref name="data"/> for <paramref name="key"/>. The array must not be mutated afterwards.</summary>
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

        /// <summary>Processes an ack (newest sequence + 32-bit history). Returns the number of objects promoted.</summary>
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
                if (!_baselines.TryGetValue(it.Key, out var b)) continue; // removed meanwhile
                if (b.HasSeq && !SeqMath.Newer(seq, b.Seq)) continue;      // an even newer packet was already acked
                b.Data = it.Data; b.Seq = seq; b.HasSeq = true;
                n++;
            }
            slot.InUse = false; slot.Items.Clear();
            InFlight--; PacketsAcked++;
            return n;
        }

        /// <summary>
        /// Declares that the receiver has <paramref name="data"/> (it was delivered reliably, e.g. join sync).
        /// Acks of packets sent before this call can no longer override it.
        /// </summary>
        public void SetBaseline(TKey key, byte[] data)
        {
            if (!_baselines.TryGetValue(key, out var b)) _baselines[key] = b = new Baseline();
            b.Data = data; b.Seq = (ushort)(_nextSeq - 1); b.HasSeq = true;
        }

        /// <summary>Forces a full resend of <paramref name="key"/>: forgets the baseline and ignores acks of packets already in flight.</summary>
        public void Forget(TKey key)
        {
            if (!_baselines.TryGetValue(key, out var b)) return;
            b.Data = null; b.Seq = (ushort)(_nextSeq - 1); b.HasSeq = true;
        }

        /// <summary>Stops tracking <paramref name="key"/> (object unregistered).</summary>
        public void Remove(TKey key) => _baselines.Remove(key);

        /// <summary>Drops every baseline and in-flight record but keeps the sequence counter (the receiver's ack window stays valid).</summary>
        public void ResetBaselines()
        {
            _baselines.Clear();
            foreach (var s in _ring) { s.InUse = false; s.Items.Clear(); }
            _open = null;
            InFlight = 0;
        }
    }
}
