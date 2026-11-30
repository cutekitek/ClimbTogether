using System;

namespace ClimbTogether.Networking
{
    /// <summary>
    /// Per-speaker playout buffer for decoded 16 kHz voice frames (Unity-free, unit-tested; the Unity side guards it
    /// with a lock because frames arrive on the main thread and are read on the audio thread).
    /// <list type="bullet">
    /// <item>Frames are stored by sequence number in a small ring. Playback starts once <see cref="TargetFrames"/>
    /// frames are queued (prefill, absorbs network jitter), from the oldest one.</item>
    /// <item>A frame older than the playout position is late and dropped. A missing frame while later ones are queued
    /// is concealed (the last frame repeated at half level, then silence) and counted.</item>
    /// <item>An empty buffer is an underrun: playback stops (short fade) and waits for a new prefill. A frame flagged
    /// as the start of a talk spurt resets the buffer, so pauses between sentences never count as losses.</item>
    /// <item>More than <see cref="MaxFrames"/> queued frames (clock drift, a burst after a stall): the oldest are
    /// skipped so latency stays bounded.</item>
    /// </list>
    /// </summary>
    public sealed class VoiceJitterBuffer
    {
        private const int Ring = 32;

        public int FrameSamples { get; }
        public int TargetFrames = 3;   // 120 ms prefill
        public int MaxFrames = 12;     // 480 ms cap

        private readonly float[][] _frames = new float[Ring][];
        private readonly int[] _len = new int[Ring];
        private readonly ushort[] _seqOf = new ushort[Ring];
        private readonly bool[] _has = new bool[Ring];

        private bool _playing, _anyReceived;
        private ushort _next;           // next sequence to play
        private ushort _highest;        // highest sequence received
        private float[] _cur;           // frame being played
        private int _curLen, _curPos;
        private float[] _last;          // last played frame (concealment)
        private int _lastLen, _concealed;
        private float _fade = 1f;

        // ---- statistics (read by the main thread for logs)
        public long Received, Played, Late, Concealed, Underruns, Skipped, Gaps, Duplicates, Resets;

        public VoiceJitterBuffer(int frameSamples = VoiceFormat.FrameSamples)
        {
            FrameSamples = frameSamples;
            for (int i = 0; i < Ring; i++) _frames[i] = new float[frameSamples];
            _last = new float[frameSamples];
        }

        public bool Playing => _playing;

        /// <summary>Frames queued and not yet played (excluding the one being played).</summary>
        public int Queued
        {
            get { int n = 0; for (int i = 0; i < Ring; i++) if (_has[i]) n++; return n; }
        }

        private static int Diff(ushort a, ushort b) => (short)(ushort)(a - b); // a - b with wrap-around

        /// <summary>Adds a decoded frame. <paramref name="spurtStart"/>: first frame after the speaker's silence.</summary>
        public void Push(ushort seq, float[] samples, int count, bool spurtStart)
        {
            if (count <= 0) return;
            if (count > FrameSamples) count = FrameSamples; // FrameSamples is the per-frame capacity
            Received++;
            if (spurtStart && _anyReceived && (Diff(seq, _highest) > 0 || Math.Abs(Diff(seq, _highest)) > Ring))
            {
                // a new talk spurt: whatever is still queued from the last one plays out first unless it is stale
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
            if (_has[slot]) Skipped++; // a much older frame still sitting there
            Array.Copy(samples, 0, _frames[slot], 0, count);
            _len[slot] = count; // frames may be shorter or longer than 40 ms (Steam chunks); capacity bounds them
            _seqOf[slot] = seq;
            _has[slot] = true;

            if (!_playing && Queued >= TargetFrames) StartPlayout();
            else if (_playing) TrimLatency();
        }

        private void StartPlayout()
        {
            // start from the oldest queued frame
            bool found = false; ushort oldest = 0;
            for (int i = 0; i < Ring; i++)
                if (_has[i] && (!found || Diff(_seqOf[i], oldest) < 0)) { oldest = _seqOf[i]; found = true; }
            if (!found) return;
            _next = oldest;
            _playing = true;
            _concealed = 0;
            _fade = 0f; // fade in over the first few ms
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

        /// <summary>Removes everything (speaker left, voice off).</summary>
        public void Reset()
        {
            ClearQueue();
            _playing = false; _anyReceived = false; _concealed = 0;
        }

        /// <summary>
        /// Fills <paramref name="count"/> samples (always the full request; silence when nothing is playing).
        /// Returns the count (for use as a resampler pull function).
        /// </summary>
        public int Read(float[] dst, int count)
        {
            int o = 0;
            while (o < count)
            {
                if (!_playing) { Array.Clear(dst, o, count - o); return count; }
                if (_cur == null || _curPos >= _curLen)
                {
                    if (!NextFrame()) continue; // underrun: loop clears the rest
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
                // a hole: conceal with the previous frame at half level (once), then silence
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
            // nothing queued: underrun, wait for the next prefill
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
