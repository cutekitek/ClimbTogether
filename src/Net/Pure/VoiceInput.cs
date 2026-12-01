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
