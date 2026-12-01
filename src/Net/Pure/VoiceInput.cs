using System;
using System.Collections.Generic;

namespace ClimbTogether.Networking
{
    /// <summary>
    /// Microphone gain, applied to captured samples before the voice-activity check and the encoder.
    /// <para>Default 2.0 (+6 dB). Typical headset and desk microphones at the Windows default input level deliver
    /// speech around -30 to -24 dBFS RMS with peaks near -12 dBFS. Played back through distance attenuation and under
    /// the game's own sound, that was too quiet. +6 dB brings speech to about -24 to -18 dBFS RMS, the usual level for
    /// voice chat and broadcast speech. Peaks that would pass full scale go through <see cref="VoiceDsp.SoftClip"/>,
    /// which is linear up to ±0.8 and saturates smoothly to ±1, so loud talkers are compressed instead of wrapping or
    /// hard-clipping.</para>
    /// </summary>
    public static class VoiceMicGain
    {
        public const float Default = 2f;
        public const float Min = 0f;
        public const float Max = 4f;
        /// <summary>Slider step (5 %).</summary>
        public const float Step = 0.05f;

        public static float Clamp(float g) => float.IsNaN(g) ? Default : Math.Max(Min, Math.Min(Max, g));

        /// <summary>Snaps to the slider step and clamps.</summary>
        public static float Snap(float g) => Clamp((float)Math.Round(Clamp(g) / Step) * Step);

        /// <summary>One sample: gain, then soft clip (the result is always within ±1).</summary>
        public static float Apply(float x, float gain) => VoiceDsp.SoftClip(x * gain);

        public static void Apply(float[] buf, int offset, int count, float gain)
        {
            for (int i = 0; i < count; i++) buf[offset + i] = Apply(buf[offset + i], gain);
        }

        /// <summary>Gain in dB (-120 for 0).</summary>
        public static float ToDb(float gain) => gain <= 1e-6f ? -120f : 20f * (float)Math.Log10(gain);

        /// <summary>"200%"</summary>
        public static string Percent(float gain) => (int)Math.Round(Clamp(gain) * 100f) + "%";
    }

    /// <summary>
    /// The gain a receiver applies to a frame, carried in every frame header (one byte, 1/32 steps, 0 to 7.97).
    /// ADPCM frames are amplified by the sender before encoding (better codec SNR, and the gate sees the real level), so
    /// they carry 1.0. Steam voice packets can't be re-encoded here (no Opus encoder), so they carry the sender's mic
    /// gain and every receiver applies it to the decoded PCM: the Mic Volume slider works the same on both codecs.
    /// </summary>
    public static class VoiceRxGain
    {
        public const byte Unity = 32;
        public const float Step = 1f / 32f;

        public static byte Encode(float gain)
        {
            if (float.IsNaN(gain) || gain <= 0f) return 0;
            double q = Math.Round(gain * 32.0);
            return q >= 255 ? (byte)255 : (byte)q;
        }

        public static float Decode(byte q) => q * Step;

        /// <summary>Scales in place (no clipping: the receiver's auto gain and limiter follow).</summary>
        public static void Apply(float[] buf, int offset, int count, float gain)
        {
            if (Math.Abs(gain - 1f) < 1e-6f) return;
            for (int i = 0; i < count; i++) buf[offset + i] *= gain;
        }
    }

    /// <summary>
    /// Receiver-side automatic gain control, one per speaker, applied to each decoded 40 ms frame before the jitter
    /// buffer. Players' microphones and Steam's decoded output vary a lot in level; this levels every voice to a
    /// common loudness.
    /// <list type="bullet">
    /// <item>Target: <see cref="TargetDb"/> dBFS RMS (default -16, a loud voice-chat speech level; the playback boost comes on top).</item>
    /// <item>The gain moves in dB: down quickly when a voice is too loud (<see cref="AttackSeconds"/>, 0.1 s), up
    /// slowly when it is too quiet (<see cref="ReleaseSeconds"/>, 1 s), within -<see cref="MaxCutDb"/> ..
    /// +<see cref="MaxBoostDb"/>. The first speech frame after a reset jumps straight to its gain, so the first words
    /// of a new speaker are not quiet.</item>
    /// <item>Noise gate: a frame below <see cref="GateDb"/> (silence, breathing, background) doesn't move the gain and
    /// is never boosted (at most unity), so silence isn't pumped up.</item>
    /// <item>Limiter: the frame's gain is lowered so its peak stays under <see cref="CeilingDb"/>, the gain is ramped
    /// across the frame (no zipper noise), and <see cref="VoiceDsp.SoftClip"/> catches what is left.</item>
    /// </list>
    /// </summary>
    public sealed class VoiceAgc
    {
        public bool Enabled = true;
        public float TargetDb = -16f;
        public float MaxBoostDb = 18f;
        public float MaxCutDb = 20f;
        public float GateDb = -50f;
        public float CeilingDb = -1f;
        public float AttackSeconds = 0.1f;
        public float ReleaseSeconds = 1f;

        /// <summary>The levelling gain (dB) the AGC has settled on for speech.</summary>
        public float GainDb { get; private set; }
        /// <summary>The gain (dB) applied to the last frame (with the gate and the limiter).</summary>
        public float AppliedDb { get; private set; }
        public float LastInDb { get; private set; } = -120f;
        public float LastOutDb { get; private set; } = -120f;
        /// <summary>Frames whose peak the limiter lowered.</summary>
        public long Limited { get; private set; }
        public long Gated { get; private set; }

        private bool _primed;
        private float _prevLin = 1f;

        public void Reset() { _primed = false; GainDb = 0f; AppliedDb = 0f; _prevLin = 1f; }

        public static float DbToLin(float db) => (float)Math.Pow(10.0, db / 20.0);

        /// <summary>Levels one frame in place. <paramref name="seconds"/> is the frame duration.</summary>
        public void Process(float[] buf, int offset, int count, float seconds = VoiceFormat.FrameSeconds)
        {
            if (count <= 0) return;
            double sq = 0; float peak = 0f;
            for (int i = 0; i < count; i++)
            {
                float v = buf[offset + i];
                sq += v * v;
                float a = Math.Abs(v);
                if (a > peak) peak = a;
            }
            float inRms = (float)Math.Sqrt(sq / count);
            LastInDb = VoiceDsp.ToDb(inRms);

            float applied;
            bool gated = false;
            if (!Enabled) applied = 0f;
            else if (LastInDb < GateDb)
            {
                Gated++;
                gated = true;
                applied = Math.Min(GainDb, 0f); // hold the speech gain, never boost silence
            }
            else
            {
                float desired = Math.Max(-MaxCutDb, Math.Min(MaxBoostDb, TargetDb - LastInDb));
                if (!_primed) { GainDb = desired; _primed = true; }
                else
                {
                    float tau = desired < GainDb ? AttackSeconds : ReleaseSeconds;
                    float k = 1f - (float)Math.Exp(-Math.Max(0f, seconds) / Math.Max(1e-3f, tau));
                    GainDb += (desired - GainDb) * k;
                }
                applied = GainDb;
            }

            float lin = DbToLin(applied);
            bool limited = false;
            float ceiling = DbToLin(CeilingDb);
            if (peak * lin > ceiling && peak > 0f)
            {
                lin = ceiling / peak;
                limited = true;
                Limited++;
            }
            AppliedDb = VoiceDsp.ToDb(lin);
            // ramp from the previous frame's gain; the limiter's frame gain is never exceeded at the frame's end, and
            // the soft clip catches the start of the ramp
            float g0 = limited || gated ? Math.Min(_prevLin, lin) : _prevLin; // never ramp a boost into silence or over the ceiling
            double osq = 0;
            for (int i = 0; i < count; i++)
            {
                float g = g0 + (lin - g0) * (i + 1) / count;
                float y = VoiceDsp.SoftClip(buf[offset + i] * g);
                buf[offset + i] = y;
                osq += y * y;
            }
            _prevLin = lin;
            LastOutDb = VoiceDsp.ToDb((float)Math.Sqrt(osq / count));
        }
    }

    /// <summary>
    /// The playback stage of a remote voice (audio thread): distance × per-player volume × OutputVolume × the
    /// playback boost, then a soft limiter whose ceiling is above full scale.
    /// <para>Why: measured in the game's final mix (dev <c>voicemixprobe</c>), the game's own sound is as loud as a 2D
    /// source at about 0 dBFS RMS that bypasses the mixers (its effects go through a mixer group that adds +2..+6 dB),
    /// while a voice levelled to -18 dBFS RMS was 17-19 dB under it (and 3 dB more through the UI group it used).
    /// A source can't reach that level within ±1, so the voice gets <see cref="DefaultBoostDb"/> of make-up gain and
    /// may use up to <see cref="Headroom"/> (+8 dBFS) in Unity's float mix bus; the soft limiter keeps its peaks under
    /// that.</para>
    /// </summary>
    public static class VoicePlayback
    {
        public const float DefaultBoostDb = 14f;
        public const float MaxBoostDb = 24f;
        /// <summary>Output ceiling (linear; 2.5 = +8 dBFS in the float mix bus).</summary>
        public const float Headroom = 2.5f;

        public static float Gain(float distanceGain, float userVolume, float outputVolume, float boostDb) =>
            Math.Max(0f, distanceGain) * Math.Max(0f, userVolume) * Math.Max(0f, outputVolume) * VoiceAgc.DbToLin(Math.Max(0f, Math.Min(MaxBoostDb, boostDb)));

        /// <summary>Soft limiter: linear up to 0.8 × <see cref="Headroom"/>, then saturating to ±Headroom.</summary>
        public static float Shape(float x) => Headroom * VoiceDsp.SoftClip(x / Headroom);
    }

    /// <summary>
    /// The input level meter of the audio settings page: dBFS → bar fraction, the activation threshold range, and the
    /// meter ballistics (instant attack, linear release in dB/s). The threshold slider spans the same dB range as the
    /// bar, so its handle is the threshold marker.
    /// </summary>
    public static class VoiceMeter
    {
        public const float MinDb = -70f;
        public const float MaxDb = 0f;
        /// <summary>The activation threshold may go from MinDb to this (a higher threshold would cut normal speech).</summary>
        public const float MaxThresholdDb = -10f;
        public const float DefaultThresholdDb = -42f;
        public const float ReleaseDbPerSecond = 40f;

        /// <summary>Position on the bar, 0 (MinDb or below) to 1 (MaxDb or above).</summary>
        public static float Fraction(float db)
        {
            if (float.IsNaN(db)) return 0f;
            float f = (db - MinDb) / (MaxDb - MinDb);
            return f < 0f ? 0f : f > 1f ? 1f : f;
        }

        /// <summary>Inverse of <see cref="Fraction"/>.</summary>
        public static float DbAt(float fraction)
        {
            if (float.IsNaN(fraction)) fraction = 0f;
            fraction = Math.Max(0f, Math.Min(1f, fraction));
            return MinDb + fraction * (MaxDb - MinDb);
        }

        /// <summary>Threshold clamped to [MinDb, MaxThresholdDb] and rounded to 1 dB.</summary>
        public static float ClampThreshold(float db) =>
            float.IsNaN(db) ? DefaultThresholdDb : (float)Math.Round(Math.Max(MinDb, Math.Min(MaxThresholdDb, db)));

        /// <summary>Displayed level: jumps up to a louder level at once, falls at <paramref name="releaseDbPerSec"/>.</summary>
        public static float Smooth(float shownDb, float levelDb, float dt, float releaseDbPerSec = ReleaseDbPerSecond)
        {
            if (float.IsNaN(shownDb) || shownDb < MinDb) shownDb = MinDb;
            if (float.IsNaN(levelDb)) levelDb = MinDb;
            if (levelDb >= shownDb) return levelDb;
            float fallen = shownDb - Math.Max(0f, dt) * releaseDbPerSec;
            return Math.Max(levelDb, Math.Max(MinDb, fallen));
        }

        /// <summary>The level is at or above the threshold (the gate would open).</summary>
        public static bool Above(float levelDb, float thresholdDb) => levelDb >= thresholdDb;
    }

    /// <summary>
    /// The input device selector's options: "Default" (the system default device, empty name in the config), then
    /// every device the system reports, then the configured device when it is missing (unplugged), so the selection
    /// is never silently lost.
    /// </summary>
    public static class VoiceDeviceList
    {
        public const string DefaultLabel = "Default";
        public const string MissingSuffix = " (not found)";

        /// <summary>Builds the option labels and returns the index of <paramref name="configured"/>.</summary>
        public static List<string> Options(string[] devices, string configured, out int selected, out List<string> names)
        {
            var labels = new List<string> { DefaultLabel };
            names = new List<string> { "" };
            selected = 0;
            if (devices != null)
                foreach (var d in devices)
                {
                    if (string.IsNullOrEmpty(d) || names.Contains(d)) continue;
                    names.Add(d); labels.Add(d);
                    if (d == configured) selected = names.Count - 1;
                }
            if (!string.IsNullOrEmpty(configured) && selected == 0)
            {
                names.Add(configured); labels.Add(configured + MissingSuffix);
                selected = names.Count - 1;
            }
            return labels;
        }
    }
}
