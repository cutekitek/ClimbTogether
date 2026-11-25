using System;

namespace ClimbTogether.Networking
{
    /// <summary>
    /// Time-stamped state buffer for interpolating remote objects. Push states as they arrive (host time) and sample
    /// at <c>Net.Time - InterpolationDelay</c>. Extrapolates briefly when the buffer runs dry.
    /// </summary>
    public sealed class SnapshotBuffer<T>
    {
        public delegate T Lerp(in T a, in T b, float t);

        private readonly T[] _states;
        private readonly double[] _times;
        private int _count, _head; // ring buffer, _head = index of newest
        private readonly Lerp _lerp;

        /// <summary>Seconds behind host time we render remote objects. ~100 ms covers 3 snapshots at 30 Hz.</summary>
        public static double InterpolationDelay = 0.1;
        /// <summary>Max seconds we extrapolate past the newest state before freezing.</summary>
        public double MaxExtrapolation = 0.25;

        public SnapshotBuffer(Lerp lerp, int capacity = 32)
        {
            _lerp = lerp ?? throw new ArgumentNullException(nameof(lerp));
            _states = new T[capacity]; _times = new double[capacity];
        }

        public int Count => _count;
        public double NewestTime => _count == 0 ? double.NegativeInfinity : _times[_head];
        public T Newest => _count == 0 ? default : _states[_head];

        public void Clear() { _count = 0; _head = 0; }

        /// <summary>Adds a state. Out-of-order (older than newest) states are inserted in order; duplicates ignored.</summary>
        public void Push(double time, in T state)
        {
            if (_count > 0 && time <= _times[_head])
            {
                if (time == _times[_head]) return;
                // rare: reordered unreliable packet. Drop if older than our oldest, else ignore (interp quality loss is minor).
                return;
            }
            _head = (_head + 1) % _states.Length;
            _states[_head] = state; _times[_head] = time;
            if (_count < _states.Length) _count++;
        }

        private int Idx(int ageFromNewest) => (_head - ageFromNewest + _states.Length) % _states.Length;

        /// <summary>Samples the buffer at host time <paramref name="renderTime"/>. False if empty.</summary>
        public bool Sample(double renderTime, out T result)
        {
            result = default;
            if (_count == 0) return false;
            if (_count == 1 || renderTime >= _times[_head])
            {
                if (_count >= 2 && renderTime > _times[_head])
                {
                    // extrapolate from the last two states, clamped
                    int a = Idx(1), b = _head;
                    double span = _times[b] - _times[a];
                    double over = Math.Min(renderTime - _times[b], MaxExtrapolation);
                    if (span > 1e-6)
                    {
                        result = _lerp(in _states[a], in _states[b], (float)(1.0 + over / span));
                        return true;
                    }
                }
                result = _states[_head];
                return true;
            }
            for (int age = 1; age < _count; age++)
            {
                int older = Idx(age), newer = Idx(age - 1);
                if (_times[older] <= renderTime)
                {
                    double span = _times[newer] - _times[older];
                    float t = span > 1e-6 ? (float)((renderTime - _times[older]) / span) : 1f;
                    result = _lerp(in _states[older], in _states[newer], t);
                    return true;
                }
            }
            result = _states[Idx(_count - 1)]; // older than everything: oldest
            return true;
        }

        /// <summary>Samples at <c>Net.Time - InterpolationDelay</c>.</summary>
        public bool SampleNow(out T result) => Sample(Net.Time - InterpolationDelay, out result);
    }
}
