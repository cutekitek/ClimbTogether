using System;

namespace ClimbTogether.Networking
{
    public sealed class VoiceJitterBuffer
    {
        private const int Ring = 32;

        public int FrameSamples { get; }
        public int TargetFrames = 3;
        public int MaxFrames = 12;

        private readonly float[][] _frames = new float[Ring][];
        private readonly int[] _len = new int[Ring];
        private readonly ushort[] _seqOf = new ushort[Ring];
        private readonly bool[] _has = new bool[Ring];

        private bool _playing, _anyReceived;
        private ushort _next;
        private ushort _highest;
        private float[] _cur;
        private int _curLen, _curPos;
        private float[] _last;
        private int _lastLen, _concealed;
        private float _fade = 1f;

        public long Received, Played, Late, Concealed, Underruns, Skipped, Gaps, Duplicates, Resets;

        public VoiceJitterBuffer(int frameSamples = VoiceFormat.FrameSamples)
        {
            FrameSamples = frameSamples;
            for (int i = 0; i < Ring; i++) _frames[i] = new float[frameSamples];
            _last = new float[frameSamples];
        }

        public bool Playing => _playing;

        public int Queued
        {
            get { int n = 0; for (int i = 0; i < Ring; i++) if (_has[i]) n++; return n; }
        }

        private static int Diff(ushort a, ushort b) => (short)(ushort)(a - b);

        public void Push(ushort seq, float[] samples, int count, bool spurtStart)
        {
            if (count <= 0) return;
            if (count > FrameSamples) count = FrameSamples;
            Received++;
            if (spurtStart && _anyReceived && (Diff(seq, _highest) > 0 || Math.Abs(Diff(seq, _highest)) > Ring))
            {
                if (!_playing) { ClearQueue(); }
                Resets++;
            }
            else if (_anyReceived)
            {
                int d = Diff(seq, _highest);
                if (d > 1) Gaps += d - 1;
            }
            if (!_anyReceived || Diff(seq, _highest) > 0) _highest = seq;
            _anyReceived = true;

            if (_playing && Diff(seq, _next) < 0) { Late++; return; }
            if (_playing && Diff(seq, _next) >= Ring) { ClearQueue(); _playing = false; Resets++; }

            int slot = seq % Ring;
            if (_has[slot] && _seqOf[slot] == seq) { Duplicates++; return; }
            if (_has[slot]) Skipped++;
            Array.Copy(samples, 0, _frames[slot], 0, count);
            _len[slot] = count;
            _seqOf[slot] = seq;
            _has[slot] = true;

            if (!_playing && Queued >= TargetFrames) StartPlayout();
            else if (_playing) TrimLatency();
        }

        private void StartPlayout()
        {
            bool found = false; ushort oldest = 0;
            for (int i = 0; i < Ring; i++)
                if (_has[i] && (!found || Diff(_seqOf[i], oldest) < 0)) { oldest = _seqOf[i]; found = true; }
            if (!found) return;
            _next = oldest;
            _playing = true;
            _concealed = 0;
            _fade = 0f;
        }

        private void TrimLatency()
        {
            int q = Queued;
            while (q > MaxFrames)
            {
                int slot = _next % Ring;
                if (_has[slot] && _seqOf[slot] == _next) { _has[slot] = false; q--; }
                Skipped++;
                _next++;
            }
        }

        private void ClearQueue()
        {
            for (int i = 0; i < Ring; i++) _has[i] = false;
            _cur = null; _curLen = _curPos = 0;
        }

        public void Reset()
        {
            ClearQueue();
            _playing = false; _anyReceived = false; _concealed = 0;
        }

        public int Read(float[] dst, int count)
        {
            int o = 0;
            while (o < count)
            {
                if (!_playing) { Array.Clear(dst, o, count - o); return count; }
                if (_cur == null || _curPos >= _curLen)
                {
                    if (!NextFrame()) continue;
                }
                int n = Math.Min(count - o, _curLen - _curPos);
                for (int i = 0; i < n; i++)
                {
                    float s = _cur[_curPos + i];
                    if (_fade < 1f) { _fade = Math.Min(1f, _fade + 1f / Math.Min(64, FrameSamples)); s *= _fade; }
                    dst[o + i] = s;
                }
                o += n; _curPos += n;
            }
            return count;
        }

        private bool NextFrame()
        {
            if (_cur != null && _curLen > 0 && !ReferenceEquals(_cur, _last))
            {
                Array.Copy(_cur, _last, _curLen);
                _lastLen = _curLen;
            }
            int slot = _next % Ring;
            if (_has[slot] && _seqOf[slot] == _next)
            {
                _cur = _frames[slot]; _curLen = _len[slot]; _curPos = 0;
                _has[slot] = false;
                _next++;
                _concealed = 0;
                Played++;
                return true;
            }
            if (Queued > 0)
            {
                Concealed++;
                _next++;
                var tmp = _scratch ?? (_scratch = new float[FrameSamples]);
                float k = _concealed == 0 && _lastLen > 0 ? 0.5f : 0f;
                int cl = _lastLen > 0 ? _lastLen : Math.Min(FrameSamples, VoiceFormat.FrameSamples);
                for (int i = 0; i < cl; i++) tmp[i] = _last[i] * k * (1f - i / (float)cl);
                _concealed++;
                _cur = tmp; _curLen = cl; _curPos = 0;
                return true;
            }
            Underruns++;
            _playing = false;
            _cur = null; _curLen = _curPos = 0;
            return false;
        }

        private float[] _scratch;

        public string Stats() =>
            $"rx {Received} played {Played} gaps {Gaps} late {Late} concealed {Concealed} underruns {Underruns} skipped {Skipped} dup {Duplicates} resets {Resets} queued {Queued}{(_playing ? " playing" : "")}";
    }
}
