using System;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.UI.Voice
{
    internal sealed class VoiceSpeaker
    {
        public readonly byte Peer;
        public readonly GameObject Go;
        public readonly AudioSource Source;
        private readonly object _lock = new object();
        private readonly VoiceJitterBuffer _jb = new VoiceJitterBuffer(4096);
        private readonly VoiceResampler _rs = new VoiceResampler();
        private readonly Func<float[], int, int> _pull;
        private float[] _mono = new float[2048];

        private volatile float _targetGain;
        private float _gain;
        public static volatile int OutputRate = 48000;

        public long Frames, Undecodable;
        public float LastRms, LastDb = -120f, RawDb = -120f, RxGain = 1f;
        public readonly VoiceAgc Agc = new VoiceAgc();
        public double LastFrameTime = -10, LastAudibleTime = -10;
        public VoiceRoute Route = VoiceRoute.Spatial;
        public float Distance = -1f, DistanceGain, UserGain = 1f;
        public string Where = "";
        private readonly object _statLock = new object();
        private long _consumed; private double _outSq; private long _outN;
        private double _actSq; private long _actN; private float _outPeak;
        private string _outText;
        private double _outTextAt = -10;

        private static AudioClip _dc;

        public VoiceSpeaker(byte peer)
        {
            Peer = peer;
            _pull = PullLocked;
            Go = new GameObject("CT_Voice_" + peer);
            UnityEngine.Object.DontDestroyOnLoad(Go);
            Source = Go.AddComponent<AudioSource>();
            Source.playOnAwake = false;
            Source.loop = true;
            Source.clip = DcClip();
            Source.dopplerLevel = 0f;
            Source.spatialBlend = 1f;
            Source.rolloffMode = AudioRolloffMode.Custom;
            Source.SetCustomCurve(AudioSourceCurveType.CustomRolloff, AnimationCurve.Constant(0f, 1f, 1f));
            Source.minDistance = 1f;
            Source.maxDistance = 1000f;
            Source.priority = 0;
            Source.ignoreListenerPause = true;
            Source.bypassReverbZones = true;
            Source.reverbZoneMix = 0f;
            Source.spread = 0f;
            UpdateMixer();
            var f = Go.AddComponent<VoiceFilter>();
            f.Owner = this;
            Source.Play();
        }

        private VoiceOutputMixer _mixer = (VoiceOutputMixer)(-1);

        public static UnityEngine.Audio.AudioMixerGroup MixerGroup(VoiceOutputMixer m)
        {
            try
            {
                var am = AudioManager.instance;
                if (am == null) return null;
                return m == VoiceOutputMixer.UI ? am.UIMixer : m == VoiceOutputMixer.Game ? am.gameMixer : null;
            }
            catch { return null; }
        }

        public void UpdateMixer()
        {
            var m = VoiceConfig.OutputMixerValue;
            if (m == _mixer && (m == VoiceOutputMixer.None || Source.outputAudioMixerGroup != null)) return;
            _mixer = m;
            Source.outputAudioMixerGroup = MixerGroup(m);
        }

        private static AudioClip DcClip()
        {
            if (_dc != null) return _dc;
            int rate = AudioSettings.outputSampleRate > 0 ? AudioSettings.outputSampleRate : 48000;
            var data = new float[rate];
            for (int i = 0; i < data.Length; i++) data[i] = 1f;
            _dc = AudioClip.Create("ct_voice_dc", rate, 1, rate, false);
            _dc.SetData(data, 0);
            _dc.hideFlags = HideFlags.DontSave;
            return _dc;
        }

        public void Push(ushort seq, float[] pcm, int n, bool spurt)
        {
            lock (_lock) _jb.Push(seq, pcm, n, spurt);
        }

        public void ResetBuffer() { lock (_lock) { _jb.Reset(); _rs.Reset(); } }

        public string BufferStats()
        {
            VoiceJitterStats s;
            lock (_lock) s = _jb.Snapshot();
            return s.ToString();
        }
        public long Gaps { get { lock (_lock) return _jb.Gaps; } }

        public void SetGain(float g) => _targetGain = g;
        public float TargetGain => _targetGain;

        public string OutputStats()
        {
            double now = Time.realtimeSinceStartupAsDouble;
            if (_outText != null && now - _outTextAt < 1.0) return _outText;
            long n, an, consumed; double sq, asq; float peak;
            lock (_statLock)
            {
                n = _outN; an = _actN; sq = _outSq; asq = _actSq; peak = _outPeak; consumed = _consumed;
                _outN = 0; _outSq = 0; _actN = 0; _actSq = 0; _outPeak = 0f;
            }
            float rms = n > 0 ? (float)Math.Sqrt(sq / n) : 0f;
            float act = an > 0 ? (float)Math.Sqrt(asq / an) : 0f;
            _outTextAt = now;
            return _outText = $"consumed {consumed} out {VoiceDsp.ToDb(rms):0.0} dB (while sounding {VoiceDsp.ToDb(act):0.0} dB, peak {VoiceDsp.ToDb(peak):0.0} dBFS)";
        }

        private int PullLocked(float[] buf, int n) => _jb.Read(buf, n);

        internal void Render(float[] data, int channels)
        {
            if (channels <= 0) return;
            int frames = data.Length / channels;
            if (_mono.Length < frames) _mono = new float[frames];
            lock (_lock) _rs.Pull(_mono, 0, frames, VoiceFormat.SampleRate / (double)Math.Max(8000, OutputRate), _pull);
            float g0 = _gain, g1 = _targetGain;
            double sq = 0, asq = 0;
            long an = 0;
            float peak = 0f;
            for (int f = 0; f < frames; f++)
            {
                float g = g0 + (g1 - g0) * (f + 1) / frames;
                float v = VoicePlayback.Shape(_mono[f] * g);
                sq += v * v;
                float a = Math.Abs(v);
                if (a > peak) peak = a;
                if (a > 0.0005f) { asq += v * v; an++; }
                int b = f * channels;
                for (int c = 0; c < channels; c++) data[b + c] *= v;
            }
            _gain = g1;
            lock (_statLock)
            {
                _consumed += frames;
                _outSq += sq; _outN += frames;
                _actSq += asq; _actN += an;
                if (peak > _outPeak) _outPeak = peak;
            }
        }

        public void Destroy()
        {
            if (Go != null) UnityEngine.Object.Destroy(Go);
        }
    }

    internal sealed class VoiceFilter : MonoBehaviour
    {
        internal VoiceSpeaker Owner;
        private void OnAudioFilterRead(float[] data, int channels)
        {
            var o = Owner;
            if (o == null) { Array.Clear(data, 0, data.Length); return; }
            try { o.Render(data, channels); } catch { Array.Clear(data, 0, data.Length); }
        }
    }
}
