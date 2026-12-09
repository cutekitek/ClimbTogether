using System;
using System.Collections.Generic;

namespace ClimbTogether.Networking.Transport
{
    public sealed class DelayLine<T>
    {
        private struct Item { public double At; public long Seq; public T Value; }

        private readonly List<Item> _items = new List<Item>();
        private readonly Random _rng;
        private long _seq;
        private double _lastReliableAt = double.MinValue;

        public DelayLine(int seed = 12345) { _rng = new Random(seed); }

        public int Count => _items.Count;

        public bool Enqueue(T value, bool reliable, double now, NetworkSimulation sim)
        {
            double at = now;
            if (sim != null && sim.Enabled)
            {
                double delayMs = sim.LatencyMs;
                if (sim.JitterMs > 0) delayMs += (_rng.NextDouble() * 2.0 - 1.0) * sim.JitterMs;
                if (delayMs < 0) delayMs = 0;
                at = now + delayMs / 1000.0;
                if (sim.LossPercent > 0 && _rng.NextDouble() * 100.0 < sim.LossPercent)
                {
                    if (!reliable) return false;
                    at += (2.0 * sim.LatencyMs + 30.0) / 1000.0;
                }
            }
            if (reliable)
            {
                if (at < _lastReliableAt) at = _lastReliableAt;
                _lastReliableAt = at;
            }
            _items.Add(new Item { At = at, Seq = _seq++, Value = value });
            return true;
        }

        public bool TryDequeue(double now, out T value)
        {
            int best = -1;
            for (int i = 0; i < _items.Count; i++)
            {
                var it = _items[i];
                if (it.At > now) continue;
                if (best < 0 || it.At < _items[best].At || (it.At == _items[best].At && it.Seq < _items[best].Seq)) best = i;
            }
            if (best < 0) { value = default; return false; }
            value = _items[best].Value;
            _items.RemoveAt(best);
            return true;
        }

        public void Clear() { _items.Clear(); _lastReliableAt = double.MinValue; }
    }

    public struct TransportEvent
    {
        public enum Kind : byte { Connected, Disconnected, Data }
        public Kind Type;
        public int Connection;
        public ArraySegment<byte> Data;
        public string Reason;
        public bool Reliable;

        public static TransportEvent MakeConnected(int c) => new TransportEvent { Type = Kind.Connected, Connection = c, Reliable = true };
        public static TransportEvent MakeDisconnected(int c, string reason) => new TransportEvent { Type = Kind.Disconnected, Connection = c, Reason = reason, Reliable = true };
        public static TransportEvent MakeData(int c, ArraySegment<byte> data, bool reliable) => new TransportEvent { Type = Kind.Data, Connection = c, Data = data, Reliable = reliable };
    }
}
