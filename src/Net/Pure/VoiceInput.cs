using System;
using System.Collections.Generic;

namespace ClimbTogether.Networking
{
    public static class VoiceMicGain
    {
        public const float Default = 2f;
        public const float Min = 0f;
        public const float Max = 4f;
        public const float Step = 0.05f;

        public static float Clamp(float g) => float.IsNaN(g) ? Default : Math.Max(Min, Math.Min(Max, g));

        public static float Snap(float g) => Clamp((float)Math.Round(Clamp(g) / Step) * Step);

        public static float Apply(float x, float gain) => VoiceDsp.SoftClip(x * gain);

        public static void Apply(float[] buf, int offset, int count, float gain)
        {
            for (int i = 0; i < count; i++) buf[offset + i] = Apply(buf[offset + i], gain);
        }

        public static float ToDb(float gain) => gain <= 1e-6f ? -120f : 20f * (float)Math.Log10(gain);

        public static string Percent(float gain) => (int)Math.Round(Clamp(gain) * 100f) + "%";
    }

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

        public static void Apply(float[] buf, int offset, int count, float gain)
        {
            if (Math.Abs(gain - 1f) < 1e-6f) return;
            for (int i = 0; i < count; i++) buf[offset + i] *= gain;
        }
    }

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

        public float GainDb { get; private set; }
        public float AppliedDb { get; private set; }
        public float LastInDb { get; private set; } = -120f;
        public float LastOutDb { get; private set; } = -120f;
        public long Limited { get; private set; }
        public long Gated { get; private set; }

        private bool _primed;
        private float _prevLin = 1f;

        public void Reset() { _primed = false; GainDb = 0f; AppliedDb = 0f; _prevLin = 1f; }

        public static float DbToLin(float db) => (float)Math.Pow(10.0, db / 20.0);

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
                applied = Math.Min(GainDb, 0f);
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
            float g0 = limited || gated ? Math.Min(_prevLin, lin) : _prevLin;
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

    public static class VoicePlayback
    {
        public const float DefaultBoostDb = 14f;
        public const float MaxBoostDb = 24f;
        public const float Headroom = 2.5f;

        public static float Gain(float distanceGain, float userVolume, float outputVolume, float boostDb) =>
            Math.Max(0f, distanceGain) * Math.Max(0f, userVolume) * Math.Max(0f, outputVolume) * VoiceAgc.DbToLin(Math.Max(0f, Math.Min(MaxBoostDb, boostDb)));

        public static float Shape(float x) => Headroom * VoiceDsp.SoftClip(x / Headroom);
    }

    public static class VoiceMeter
    {
        public const float MinDb = -70f;
        public const float MaxDb = 0f;
        public const float MaxThresholdDb = -10f;
        public const float DefaultThresholdDb = -42f;
        public const float ReleaseDbPerSecond = 40f;

        public static float Fraction(float db)
        {
            if (float.IsNaN(db)) return 0f;
            float f = (db - MinDb) / (MaxDb - MinDb);
            return f < 0f ? 0f : f > 1f ? 1f : f;
        }

        public static float DbAt(float fraction)
        {
            if (float.IsNaN(fraction)) fraction = 0f;
            fraction = Math.Max(0f, Math.Min(1f, fraction));
            return MinDb + fraction * (MaxDb - MinDb);
        }

        public static float ClampThreshold(float db) =>
            float.IsNaN(db) ? DefaultThresholdDb : (float)Math.Round(Math.Max(MinDb, Math.Min(MaxThresholdDb, db)));

        public static float Smooth(float shownDb, float levelDb, float dt, float releaseDbPerSec = ReleaseDbPerSecond)
        {
            if (float.IsNaN(shownDb) || shownDb < MinDb) shownDb = MinDb;
            if (float.IsNaN(levelDb)) levelDb = MinDb;
            if (levelDb >= shownDb) return levelDb;
            float fallen = shownDb - Math.Max(0f, dt) * releaseDbPerSec;
            return Math.Max(levelDb, Math.Max(MinDb, fallen));
        }

        public static bool Above(float levelDb, float thresholdDb) => levelDb >= thresholdDb;
    }

    public static class VoiceDeviceList
    {
        public const string DefaultLabel = "Default";
        public const string MissingSuffix = " (not found)";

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
