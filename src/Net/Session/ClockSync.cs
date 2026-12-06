using System;

namespace ClimbTogether.Networking.Session
{
    public sealed class ClockSync
    {
        public const int Window = 8;
        public const double SlewRate = 0.1;
        public const double SnapForward = 0.25;

        private readonly double[] _rtt = new double[Window];
        private readonly double[] _off = new double[Window];
        private int _count, _next;
        private double _offset, _target, _lastUpdate, _lastTime = double.MinValue;

        public double SmoothedRtt { get; private set; }
        public double LastRtt { get; private set; }
        public int SampleCount { get; private set; }
        public double Offset => _offset;
        public double TargetOffset => _target;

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
            if (SampleCount == 1 && _target > _offset) _offset = _target;
        }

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

        public double Time(double localNow)
        {
            double t = localNow + _offset;
            if (t < _lastTime) t = _lastTime;
            _lastTime = t;
            return t;
        }
    }
}
