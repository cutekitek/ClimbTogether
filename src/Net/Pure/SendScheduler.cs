using System;
using System.Collections.Generic;

namespace ClimbTogether.Networking
{
    /// <summary>
    /// Byte budget (token bucket that may go into debt). Sending is allowed while <see cref="Available"/> is positive,
    /// so an item bigger than the burst still goes out and the long-run rate equals <see cref="RatePerSec"/>.
    /// </summary>
    public sealed class TokenBucket
    {
        public float RatePerSec;
        public float Burst;
        public float Available;

        public TokenBucket(float ratePerSec, float burst) { RatePerSec = ratePerSec; Burst = burst; Available = burst; }

        public void Refill(double dt)
        {
            if (dt <= 0) return;
            Available = (float)Math.Min(Burst, Available + RatePerSec * dt);
        }

        public bool CanSpend => Available > 0f;
        public void Spend(int bytes) => Available -= bytes;
    }

    /// <summary>
    /// Per-receiver priority accumulator + budget scheduler. Each tick the caller <see cref="Offer"/>s every object
    /// that is due and changed, with a weight (relevance: near = high). An object's priority grows by its weight
    /// each tick it waits and resets when sent, so low-weight objects are delayed but never starved.
    /// <see cref="Select"/> returns the highest priorities that fit the byte budget.
    /// </summary>
    public sealed class SendScheduler<TKey, TPayload>
    {
        private struct Candidate { public TKey Key; public TPayload Payload; public int Size; public float Priority; public int Order; }

        private readonly Dictionary<TKey, float> _acc = new Dictionary<TKey, float>();
        private readonly List<Candidate> _cands = new List<Candidate>(64);
        private static readonly Comparison<Candidate> ByPriority = (a, b) =>
        {
            int c = b.Priority.CompareTo(a.Priority);
            return c != 0 ? c : a.Order.CompareTo(b.Order);
        };

        public readonly TokenBucket Bucket;

        public SendScheduler(float bytesPerSec, float burstBytes) { Bucket = new TokenBucket(bytesPerSec, burstBytes); }

        public int PendingCount => _cands.Count;

        public float PriorityOf(TKey key) => _acc.TryGetValue(key, out var p) ? p : 0f;

        /// <summary>Adds a candidate for this tick. <paramref name="sizeBytes"/> is what sending it costs.</summary>
        public void Offer(TKey key, float weight, int sizeBytes, TPayload payload)
        {
            _acc.TryGetValue(key, out float p);
            p += weight > 0f ? weight : 0.01f;
            _acc[key] = p;
            _cands.Add(new Candidate { Key = key, Payload = payload, Size = sizeBytes, Priority = p, Order = _cands.Count });
        }

        /// <summary>Object is up to date or gone: drop its accumulated priority.</summary>
        public void Forget(TKey key) => _acc.Remove(key);

        public void Clear() { _acc.Clear(); _cands.Clear(); }

        /// <summary>
        /// Picks candidates in priority order while the budget lasts (spending their size), resets their priority and
        /// appends them to <paramref name="output"/>. Unpicked candidates keep their priority for the next tick.
        /// Returns the number deferred.
        /// </summary>
        public int Select(List<KeyValuePair<TKey, TPayload>> output)
        {
            if (_cands.Count == 0) return 0;
            _cands.Sort(ByPriority);
            int i = 0;
            for (; i < _cands.Count; i++)
            {
                if (!Bucket.CanSpend) break;
                var c = _cands[i];
                Bucket.Spend(c.Size);
                _acc[c.Key] = 0f;
                output.Add(new KeyValuePair<TKey, TPayload>(c.Key, c.Payload));
            }
            int deferred = _cands.Count - i;
            _cands.Clear();
            return deferred;
        }
    }

    /// <summary>Distance-based relevance level of detail.</summary>
    public static class RelevanceLod
    {
        /// <summary>
        /// Send-rate factor for a receiver at <paramref name="distance"/>: 1 up to <paramref name="fullFraction"/> of
        /// the radius, then linearly down to <paramref name="minFactor"/> at the radius, 0 beyond it.
        /// </summary>
        public static float Factor(float distance, float radius, float fullFraction = 0.4f, float minFactor = 0.25f)
        {
            if (radius <= 0f || float.IsNaN(distance)) return 1f;
            if (distance > radius) return 0f;
            float full = radius * fullFraction;
            if (distance <= full) return 1f;
            float t = (distance - full) / Math.Max(1e-3f, radius - full);
            return 1f - (1f - minFactor) * t;
        }
    }
}
