using System;

namespace ClimbTogether.Networking.Session
{
    /// <summary>
    /// Client-side estimate of the host session clock (NTP style).
    /// <list type="bullet">
    /// <item>Every pong gives a sample: <c>offset = hostTime + rtt/2 - localReceiveTime</c>.</item>
    /// <item>The target offset is taken from the lowest-RTT sample of the last <see cref="Window"/> samples
    /// (queueing delay only ever adds latency, so the fastest round trip is the most symmetric one).</item>
    /// <item>The displayed clock never jumps backwards: corrections are slewed at up to <see cref="SlewRate"/>
    /// (10 %) of real time. Large forward corrections (&gt; <see cref="SnapForward"/>) are applied at once.</item>
    /// </list>
    /// With asymmetric latency the estimate is off by (up - down) / 2, which no round-trip protocol can observe.
    /// </summary>
    public sealed class ClockSync
    {
        public const int Window = 8;
        public const double SlewRate = 0.1;
        public const double SnapForward = 0.25;

        private readonly double[] _rtt = new double[Window];
        private readonly double[] _off = new double[Window];
        private int _count, _next;
        private double _offset, _target, _lastUpdate, _lastTime = double.MinValue;

        /// <summary>Smoothed round-trip time in seconds (0 until the first sample).</summary>
        public double SmoothedRtt { get; private set; }
        public double LastRtt { get; private set; }
        public int SampleCount { get; private set; }
        /// <summary>Current (slewed) offset: hostTime = localTime + Offset.</summary>
        public double Offset => _offset;
        /// <summary>Best current estimate the slewed offset converges to.</summary>
        public double TargetOffset => _target;

        /// <summary>Seeds the clock from the Welcome message (one-way delay unknown, so this lags slightly).</summary>
        public void Init(double hostTime, double localNow)
        {
            _offset = _target = hostTime - localNow;
            _lastUpdate = localNow;
            _count = _next = 0; SampleCount = 0; SmoothedRtt = 0; LastRtt = 0;
            _lastTime = double.MinValue;
        }

        public void AddSample(double localSend, double hostTime, double localRecv)
        {
            double rtt = localRecv - localSend;
            if (rtt < 0 || rtt > 10) return;
            LastRtt = rtt;
            SmoothedRtt = SampleCount == 0 ? rtt : SmoothedRtt * 0.875 + rtt * 0.125;
            SampleCount++;
            _rtt[_next] = rtt;
            _off[_next] = hostTime + rtt * 0.5 - localRecv;
            _next = (_next + 1) % Window;
            if (_count < Window) _count++;

            int best = 0;
            for (int i = 1; i < _count; i++) if (_rtt[i] < _rtt[best]) best = i;
            _target = _off[best];
            if (SampleCount == 1 && _target > _offset) _offset = _target; // first real sample: catch up the one-way delay
        }

        /// <summary>Advances the slew. Call once per frame.</summary>
        public void Update(double localNow)
        {
            double dt = localNow - _lastUpdate;
            if (dt <= 0) return;
            _lastUpdate = localNow;
            double err = _target - _offset;
            if (err > SnapForward) { _offset = _target; return; }
            double max = SlewRate * dt;
            _offset += Math.Max(-max, Math.Min(max, err));
        }

        /// <summary>Host session time estimate; monotonic non-decreasing.</summary>
        public double Time(double localNow)
        {
            double t = localNow + _offset;
            if (t < _lastTime) t = _lastTime;
            _lastTime = t;
            return t;
        }
    }
}
