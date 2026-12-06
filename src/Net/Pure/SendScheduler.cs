using System;
using System.Collections.Generic;

namespace ClimbTogether.Networking
{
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

        public void Offer(TKey key, float weight, int sizeBytes, TPayload payload)
        {
            _acc.TryGetValue(key, out float p);
            p += weight > 0f ? weight : 0.01f;
            _acc[key] = p;
            _cands.Add(new Candidate { Key = key, Payload = payload, Size = sizeBytes, Priority = p, Order = _cands.Count });
        }

        public void Forget(TKey key) => _acc.Remove(key);

        public void Clear() { _acc.Clear(); _cands.Clear(); }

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

    public static class RelevanceLod
    {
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
