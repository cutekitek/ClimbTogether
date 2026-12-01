using System;
using System.Text;
using ClimbTogether.Networking;
using UnityEngine;
using UnityEngine.Audio;

namespace ClimbTogether.UI.Voice
{
    /// <summary>
    /// Dev measurement of the game's final audio mix (<c>voicemixprobe [seconds] [windows]</c>). A tap on the
    /// AudioListener (<see cref="ListenerTap"/>: OnAudioFilterRead on the listener sees the mixed output) measures the
    /// total power and the amplitude at given frequencies. In quiet test instances the tap clears the buffer after
    /// measuring, so nothing is ever heard.
    /// <para>Four probe tones of the same known level (sine amplitude 0.1 = -23 dBFS RMS, 2D, ignoring the pause) play
    /// at once, each through a different route: no mixer group (1000 Hz), the UI group (1250 Hz), the game effects group
    /// (1500 Hz) and the music group (1750 Hz). The synthetic voices are 440 / 660 Hz tones. Everything is compared
    /// within the same window, so the ratios hold even though quiet instances keep switching AudioListener.volume
    /// between 0 and the game's master volume:</para>
    /// <list type="bullet">
    /// <item>each group's gain relative to no group;</item>
    /// <item>the game's own sound (total power minus the tones) relative to the no-group probe, i.e. the RMS a 2D source
    /// without mixer group would need to be as loud as the game;</item>
    /// <item>each voice tone relative to the game's sound.</item>
    /// </list>
    /// Also logs AudioListener.volume and every exposed mixer parameter the game uses.
    /// </summary>
    internal static class VoiceMixProbe
    {
        private const float ProbeAmp = 0.1f;
        private static readonly float[] Freqs = { 440f, 660f, 1000f, 1250f, 1500f, 1750f };
        private static readonly string[] Routes = { "none", "ui", "game", "music" };
        private const int FirstProbe = 2;
        private static int _window = -1, _windows = 3;
        private static float _windowEnd;
        private static ListenerTap _tap;
        private static GameObject _toneGo;
        private static readonly AudioSource[] _tones = new AudioSource[4];
        private static readonly AudioClip[] _clips = new AudioClip[4];
        private static readonly StringBuilder _report = new StringBuilder();
        public static float WindowSeconds = 2f;

        internal static bool Running => _window >= 0;

        internal static string Start(float seconds, int windows)
        {
            if (Running) return "probe already running";
            AudioListener listener = null;
            foreach (var l in UnityEngine.Object.FindObjectsByType<AudioListener>(FindObjectsSortMode.None))
                if (l != null && l.isActiveAndEnabled) { listener = l; break; }
            if (listener == null) return "no active AudioListener";
            WindowSeconds = Mathf.Clamp(seconds, 0.5f, 10f);
            _windows = Mathf.Clamp(windows, 1, 10);
            _tap = listener.gameObject.GetComponent<ListenerTap>() ?? listener.gameObject.AddComponent<ListenerTap>();
            _tap.Rate = AudioSettings.outputSampleRate;
            _tap.Clear = Dev.QuietTest.Enabled;
            _tap.Freqs = Freqs;
            _tap.ResetStats();
            StartTones();
            _report.Clear();
            _window = 0;
            _windowEnd = Time.unscaledTime + 0.5f; // let the tones start
            CtLog.Info("[Voice] mix probe: " + Levels() + $" | tap on '{listener.name}' clear={_tap.Clear} rate {_tap.Rate}");
            return "probe started on " + listener.name;
        }

        /// <summary>The game's volume state: listener volume / pause and every exposed mixer parameter it uses.</summary>
        internal static string Levels()
        {
            var sb = new StringBuilder();
            sb.Append($"AudioListener.volume {AudioListener.volume:0.00} pause={AudioListener.pause}");
            try
            {
                var am = AudioManager.instance;
                if (am != null)
                {
                    Params(sb, "gameMixer", am.gameMixer != null ? am.gameMixer.audioMixer : null, "MasterVolume", "AmbienceVolume", "EffectsVolume", "AnnouncerVolume", "pitch");
                    Params(sb, "soundtrackMixer", am.soundtrackMixer != null ? am.soundtrackMixer.audioMixer : null, "MasterVolume");
                    Params(sb, "UIMixer", am.UIMixer != null ? am.UIMixer.audioMixer : null, "MasterVolume");
                }
                else sb.Append(" | no AudioManager");
                var s = SettingsManager.settings;
                if (s != null) sb.Append($" | settings master {s.masterVolume:0.00} music {s.musicVolume:0.00} ambience {s.ambienceVolume:0.00} announcer {s.announcerVolume:0.00}");
            }
            catch (Exception e) { sb.Append(" | " + e.Message); }
            return sb.ToString();
        }

        private static void Params(StringBuilder sb, string label, AudioMixer m, params string[] names)
        {
            if (m == null) { sb.Append($" | {label}: none"); return; }
            sb.Append($" | {label} '{m.name}':");
            foreach (var n in names) sb.Append(m.GetFloat(n, out float v) ? $" {n} {v:0.0}" : $" {n} -");
        }

        private static void StartTones()
        {
            int rate = AudioSettings.outputSampleRate > 0 ? AudioSettings.outputSampleRate : 48000;
            _toneGo = new GameObject("CT_VoiceProbeTones");
            UnityEngine.Object.DontDestroyOnLoad(_toneGo);
            AudioManager am = null;
            try { am = AudioManager.instance; } catch { }
            for (int k = 0; k < 4; k++)
            {
                float f = Freqs[FirstProbe + k];
                var data = new float[rate]; // 1 s loop, whole cycles
                for (int i = 0; i < rate; i++) data[i] = ProbeAmp * Mathf.Sin(2f * Mathf.PI * f * i / rate);
                _clips[k] = AudioClip.Create("ct_probe_" + f, rate, 1, rate, false);
                _clips[k].SetData(data, 0);
                var s = _toneGo.AddComponent<AudioSource>();
                s.clip = _clips[k]; s.loop = true; s.spatialBlend = 0f; s.ignoreListenerPause = true;
                s.bypassReverbZones = true; s.reverbZoneMix = 0f; s.volume = 1f;
                s.outputAudioMixerGroup = am == null ? null : k == 1 ? am.UIMixer : k == 2 ? am.gameMixer : k == 3 ? am.soundtrackMixer : null;
                s.Play();
                _tones[k] = s;
            }
        }

        private static float Pow(float db) => (float)Math.Pow(10.0, db / 10.0);

        internal static void Update()
        {
            if (_window < 0) return;
            if (_tap == null) { Stop("listener gone"); return; }
            if (Time.unscaledTime < _windowEnd) return;
            var r = _tap.Take();
            if (_window > 0) // window 0 = settling
            {
                float none = r.ToneDb[FirstProbe];
                float probeRms = VoiceDsp.ToDb(ProbeAmp / Mathf.Sqrt(2f));
                // the game's own sound: total power minus the tones
                float tones = 0f;
                foreach (var d in r.ToneDb) tones += Pow(d);
                float game = Pow(r.TotalDb) - tones;
                float gameDb = game > 1e-12f ? 10f * Mathf.Log10(game) : -120f;
                _report.Append($"\n  window {_window}: total {r.TotalDb:0.0} dB, {r.Frames} frames");
                for (int k = 1; k < 4; k++)
                    _report.Append($" | {Routes[k]} group {r.ToneDb[FirstProbe + k] - none:+0.0;-0.0} dB vs no group");
                _report.Append($" | game sound {gameDb - none:+0.0;-0.0} dB vs the no-group probe = a 2D source at {probeRms + gameDb - none:0.0} dBFS RMS");
                _report.Append($" | voice 440 Hz {r.ToneDb[0] - gameDb:+0.0;-0.0} dB vs the game, 660 Hz {r.ToneDb[1] - gameDb:+0.0;-0.0} dB" +
                               $" (= {probeRms + r.ToneDb[0] - none:0.0} / {probeRms + r.ToneDb[1] - none:0.0} dBFS-equivalent)");
                if (_split)
                {
                    // game power relative to the no-group probe, per window: all / no ambience / no effects / no music
                    int slot = (_window - 1) % 4;
                    _splitPow[slot] += game / Mathf.Max(1e-12f, Pow(none));
                    _splitN[slot]++;
                    _report.Append($" [{SplitNames[slot]}]");
                }
            }
            _window++;
            if (_window > _windows) { Stop(null); return; }
            if (_split) ApplySplit((_window - 1) % 4);
            _windowEnd = Time.unscaledTime + WindowSeconds;
        }

        // ---------------------------------------------------------------- split: the game's sound by mixer part
        private static readonly string[] SplitNames = { "all", "ambience muted", "effects muted", "music muted" };
        private static bool _split;
        private static readonly float[] _splitPow = new float[4];
        private static readonly int[] _splitN = new int[4];
        private static float _ambience0, _effects0, _music0;

        /// <summary>Dev: windows cycle through all / AmbienceVolume -80 / EffectsVolume -80 / music -80 (restored after).</summary>
        internal static string StartSplit(float seconds, int rounds)
        {
            var am = AudioManager.instance;
            if (am == null || am.gameMixer == null || am.soundtrackMixer == null) return "no AudioManager mixers";
            var gm = am.gameMixer.audioMixer; var mm = am.soundtrackMixer.audioMixer;
            if (!gm.GetFloat("AmbienceVolume", out _ambience0) || !gm.GetFloat("EffectsVolume", out _effects0) || !mm.GetFloat("MasterVolume", out _music0))
                return "mixer parameters not exposed";
            string r = Start(seconds, Mathf.Clamp(rounds, 1, 2) * 4);
            if (!Running) return r;
            _split = true;
            Array.Clear(_splitPow, 0, 4); Array.Clear(_splitN, 0, 4);
            return r + " (split by mixer part)";
        }

        private static void ApplySplit(int slot)
        {
            try
            {
                var am = AudioManager.instance;
                var gm = am.gameMixer.audioMixer; var mm = am.soundtrackMixer.audioMixer;
                gm.SetFloat("AmbienceVolume", slot == 1 ? -80f : _ambience0);
                gm.SetFloat("EffectsVolume", slot == 2 ? -80f : _effects0);
                mm.SetFloat("MasterVolume", slot == 3 ? -80f : _music0);
            }
            catch (Exception e) { CtLog.Debug("[Voice] probe split: " + e.Message); }
        }

        private static string SplitReport()
        {
            if (!_split || _splitN[0] == 0) return "";
            float probeRms = VoiceDsp.ToDb(ProbeAmp / Mathf.Sqrt(2f));
            float P(int s) => _splitN[s] > 0 ? _splitPow[s] / _splitN[s] : float.NaN;
            string Eq(float pow) => float.IsNaN(pow) || pow <= 1e-12f ? "-" : (probeRms + 10f * Mathf.Log10(pow)).ToString("0.0") + " dBFS";
            float all = P(0);
            return $"\n  game sound by part (as a 2D no-group source, RMS): all {Eq(all)}, ambience {Eq(all - P(1))}, effects {Eq(all - P(2))}, music {Eq(all - P(3))}" +
                   $" (restored AmbienceVolume {_ambience0:0.0} EffectsVolume {_effects0:0.0} music {_music0:0.0})";
        }

        private static void Stop(string why)
        {
            if (_split) ApplySplit(0); // restore the game's mixer values
            CtLog.Info("[Voice] mix probe result" + (why != null ? " (" + why + ")" : "") + ":" + _report + SplitReport() + "\n  " + Levels());
            _split = false;
            _window = -1;
            if (_toneGo != null) UnityEngine.Object.Destroy(_toneGo);
            for (int k = 0; k < 4; k++) { if (_clips[k] != null) UnityEngine.Object.Destroy(_clips[k]); _clips[k] = null; _tones[k] = null; }
            _toneGo = null;
            if (_tap != null) { UnityEngine.Object.Destroy(_tap); _tap = null; }
        }

        /// <summary>Audio-thread tap on the AudioListener: total RMS and DFT amplitude at a few frequencies.</summary>
        internal sealed class ListenerTap : MonoBehaviour
        {
            public volatile int Rate = 48000;
            public volatile bool Clear;
            public float[] Freqs = new float[0];
            private readonly object _lock = new object();
            private double _sq; private long _n;
            private double[] _re = new double[0], _im = new double[0];
            private long _t; // sample index for the DFT phase

            public struct Result { public float TotalDb; public long Frames; public float[] ToneDb; }

            public void ResetStats() { lock (_lock) { _sq = 0; _n = 0; _re = new double[Freqs.Length]; _im = new double[Freqs.Length]; } }

            public Result Take()
            {
                lock (_lock)
                {
                    var r = new Result { Frames = _n, ToneDb = new float[Freqs.Length] };
                    r.TotalDb = _n > 0 ? VoiceDsp.ToDb((float)Math.Sqrt(_sq / _n)) : -120f;
                    for (int k = 0; k < Freqs.Length && k < _re.Length; k++)
                    {
                        double amp = _n > 0 ? 2.0 * Math.Sqrt(_re[k] * _re[k] + _im[k] * _im[k]) / _n : 0;
                        r.ToneDb[k] = VoiceDsp.ToDb((float)(amp / Math.Sqrt(2.0))); // as the RMS of that sine
                    }
                    _sq = 0; _n = 0;
                    for (int k = 0; k < _re.Length; k++) { _re[k] = 0; _im[k] = 0; }
                    return r;
                }
            }

            private void OnAudioFilterRead(float[] data, int channels)
            {
                if (channels <= 0) return;
                int frames = data.Length / channels;
                double rate = Rate > 0 ? Rate : 48000;
                lock (_lock)
                {
                    if (_re.Length != Freqs.Length) { _re = new double[Freqs.Length]; _im = new double[Freqs.Length]; }
                    for (int f = 0; f < frames; f++)
                    {
                        double m = 0;
                        for (int c = 0; c < channels; c++) m += data[f * channels + c];
                        m /= channels;
                        _sq += m * m;
                        double tt = (_t + f) / rate;
                        for (int k = 0; k < Freqs.Length; k++)
                        {
                            double ph = 2 * Math.PI * Freqs[k] * tt;
                            _re[k] += m * Math.Cos(ph); _im[k] += m * Math.Sin(ph);
                        }
                    }
                    _n += frames;
                    _t += frames;
                }
                if (Clear) Array.Clear(data, 0, data.Length); // quiet test instance: measured, never heard
            }
        }
    }
}
