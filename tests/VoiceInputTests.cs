using System;
using ClimbTogether.Networking;

namespace ClimbTogether.Tests
{
    /// <summary>Microphone gain / soft clip, the settings page's level meter mapping and ballistics, device options.</summary>
    public static class VoiceInputTests
    {
        [Test]
        public static void MicGainIsLinearForSpeechAndSoftClipsPeaks()
        {
            Assert.Near(6.02f, VoiceMicGain.ToDb(VoiceMicGain.Default), 0.01f, "default gain is +6 dB");
            // below the knee the gain is exact
            Assert.Near(0.6f, VoiceMicGain.Apply(0.3f, 2f), 1e-6f);
            Assert.Near(-0.6f, VoiceMicGain.Apply(-0.3f, 2f), 1e-6f);
            Assert.Near(0f, VoiceMicGain.Apply(0.5f, 0f), 1e-6f, "0 % = silent");
            // above it: bounded, monotonic, symmetric, continuous at the knee
            float prev = 0f;
            for (int i = 1; i <= 400; i++)
            {
                float x = i / 100f;               // 0.01 .. 4.0 (gain 4 on a full-scale peak)
                float y = VoiceMicGain.Apply(x, 1f);
                Assert.True(y <= 1f && y >= prev, $"bounded and monotonic at {x}: {y}");
                Assert.Near(-y, VoiceMicGain.Apply(-x, 1f), 1e-6f);
                prev = y;
            }
            Assert.Near(0.8f, VoiceMicGain.Apply(0.8001f, 1f), 1e-3f, "continuous at the knee");
            Assert.True(VoiceMicGain.Apply(1f, 4f) > 0.99f, "hard drive saturates near full scale");
        }

        [Test]
        public static void MicGainRaisesTheFrameLevelBySixDecibels()
        {
            // a quiet 0.05 sine (about -29 dBFS RMS): gain 2 sends it 6 dB louder, with no clipping
            int n = VoiceFormat.FrameSamples;
            var raw = new float[n]; var amp = new float[n];
            for (int i = 0; i < n; i++) raw[i] = amp[i] = 0.05f * (float)Math.Sin(2 * Math.PI * 440 * i / VoiceFormat.SampleRate);
            VoiceMicGain.Apply(amp, 0, n, VoiceMicGain.Default);
            float a = VoiceDsp.ToDb(VoiceDsp.Rms(raw, 0, n)), b = VoiceDsp.ToDb(VoiceDsp.Rms(amp, 0, n));
            Assert.Near(-29.0f, a, 0.2f, "raw level");
            Assert.Near(6.02f, b - a, 0.05f, "gain in dB");
            // a loud 0.9 sine at gain 2 stays within full scale and keeps most of its energy
            for (int i = 0; i < n; i++) amp[i] = 0.9f * (float)Math.Sin(2 * Math.PI * 440 * i / VoiceFormat.SampleRate);
            VoiceMicGain.Apply(amp, 0, n, 2f);
            float peak = 0f; foreach (var v in amp) peak = Math.Max(peak, Math.Abs(v));
            Assert.True(peak <= 1f, "peak " + peak);
            Assert.True(VoiceDsp.ToDb(VoiceDsp.Rms(amp, 0, n)) > -3f, "loud input stays loud");
        }

        [Test]
        public static void MicGainSnapsAndClamps()
        {
            Assert.Near(1.5f, VoiceMicGain.Snap(1.52f), 1e-4f);
            Assert.Near(1.55f, VoiceMicGain.Snap(1.53f), 1e-4f);
            Assert.Near(VoiceMicGain.Max, VoiceMicGain.Snap(9f), 1e-6f);
            Assert.Near(VoiceMicGain.Min, VoiceMicGain.Snap(-1f), 1e-6f);
            Assert.Near(VoiceMicGain.Default, VoiceMicGain.Clamp(float.NaN), 1e-6f);
            Assert.Equal("200%", VoiceMicGain.Percent(2f));
            Assert.Equal("0%", VoiceMicGain.Percent(0f));
        }

        [Test]
        public static void MeterMapsDecibelsToTheBarAndTheThresholdMarker()
        {
            Assert.Near(0f, VoiceMeter.Fraction(-120f), 1e-6f, "silence");
            Assert.Near(0f, VoiceMeter.Fraction(VoiceMeter.MinDb), 1e-6f);
            Assert.Near(1f, VoiceMeter.Fraction(0f), 1e-6f, "full scale");
            Assert.Near(1f, VoiceMeter.Fraction(6f), 1e-6f);
            Assert.Near(0.4f, VoiceMeter.Fraction(-42f), 1e-6f, "default threshold marker at 40 % of the bar");
            Assert.Near(0f, VoiceMeter.Fraction(float.NaN), 1e-6f);
            for (float db = -70f; db <= 0f; db += 7f) Assert.Near(db, VoiceMeter.DbAt(VoiceMeter.Fraction(db)), 1e-3f, "round trip");
            // the slider spans the same range: a slider at value v puts its handle where a level of v ends
            Assert.Near(-42f, VoiceMeter.DbAt(0.4f), 1e-4f);
            Assert.True(VoiceMeter.Above(-30f, -42f) && VoiceMeter.Above(-42f, -42f) && !VoiceMeter.Above(-43f, -42f));
        }

        [Test]
        public static void ThresholdIsClampedAndRounded()
        {
            Assert.Near(-42f, VoiceMeter.ClampThreshold(-41.6f), 1e-6f);
            Assert.Near(VoiceMeter.MaxThresholdDb, VoiceMeter.ClampThreshold(-2f), 1e-6f, "dragged past -10 dB");
            Assert.Near(VoiceMeter.MinDb, VoiceMeter.ClampThreshold(-90f), 1e-6f);
            Assert.Near(VoiceMeter.DefaultThresholdDb, VoiceMeter.ClampThreshold(float.NaN), 1e-6f);
        }

        [Test]
        public static void MeterAttacksAtOnceAndReleasesSlowly()
        {
            float s = VoiceMeter.Smooth(-70f, -20f, 0.016f);
            Assert.Near(-20f, s, 1e-6f, "instant attack");
            s = VoiceMeter.Smooth(s, -60f, 0.1f);
            Assert.Near(-24f, s, 1e-4f, "40 dB/s release");
            for (int i = 0; i < 100; i++) s = VoiceMeter.Smooth(s, -60f, 0.1f);
            Assert.Near(-60f, s, 1e-4f, "settles on the level");
            Assert.Near(VoiceMeter.MinDb, VoiceMeter.Smooth(-65f, -120f, 1f), 1e-6f, "floor");
            Assert.Near(-30f, VoiceMeter.Smooth(-30f, -50f, -1f), 1e-6f, "negative dt holds");
        }

        private static float[] SineFrame(float amp, float freq = 440f, int n = VoiceFormat.FrameSamples, int phase0 = 0)
        {
            var f = new float[n];
            for (int i = 0; i < n; i++) f[i] = amp * (float)Math.Sin(2 * Math.PI * freq * (i + phase0) / VoiceFormat.SampleRate);
            return f;
        }

        private static float Db(float[] f) => VoiceDsp.ToDb(VoiceDsp.Rms(f, 0, f.Length));
        private static float Peak(float[] f) { float p = 0; foreach (var v in f) p = Math.Max(p, Math.Abs(v)); return p; }

        [Test]
        public static void RxGainRoundTripsInTheHeaderAndScalesPcm()
        {
            Assert.Equal(VoiceRxGain.Unity, VoiceRxGain.Encode(1f));
            Assert.Near(1f, VoiceRxGain.Decode(VoiceRxGain.Unity), 1e-6f);
            Assert.Near(2f, VoiceRxGain.Decode(VoiceRxGain.Encode(2f)), 1e-6f);
            Assert.Near(4f, VoiceRxGain.Decode(VoiceRxGain.Encode(4f)), 1e-6f, "the mic slider's maximum");
            Assert.Near(1.25f, VoiceRxGain.Decode(VoiceRxGain.Encode(1.25f)), 1e-6f);
            Assert.Equal((byte)0, VoiceRxGain.Encode(-1f));
            Assert.Equal((byte)0, VoiceRxGain.Encode(float.NaN));
            Assert.Equal((byte)255, VoiceRxGain.Encode(100f));
            var f = SineFrame(0.05f);
            float before = Db(f);
            VoiceRxGain.Apply(f, 0, f.Length, VoiceRxGain.Decode(VoiceRxGain.Encode(2f)));
            Assert.Near(6.02f, Db(f) - before, 0.01f, "receiver applies +6 dB");

            // the header byte travels in both frame messages
            var payload = new byte[40];
            var w = new BitWriter();
            new VoiceFrameMsg { Speaker = 1, Seq = 9, Codec = VoiceCodecId.Steam, RxGain = VoiceRxGain.Encode(3f), Route = VoiceRoute.Spatial, Payload = payload, Length = payload.Length }.Write(w);
            var m = default(VoiceFrameMsg);
            m.Read(new BitReader(w.ToArray()));
            Assert.Near(3f, VoiceRxGain.Decode(m.RxGain), 1e-6f);
            Assert.Equal(VoiceCodecId.Steam, m.Codec); Assert.Equal(VoiceRoute.Spatial, m.Route); Assert.Equal(40, m.Length);
            var w2 = new BitWriter();
            new VoiceUpMsg { Seq = 9, Codec = VoiceCodecId.Steam, SpurtStart = true, RxGain = VoiceRxGain.Encode(2.5f), Payload = payload, Length = payload.Length }.Write(w2);
            var u = default(VoiceUpMsg);
            u.Read(new BitReader(w2.ToArray()));
            Assert.Near(2.5f, VoiceRxGain.Decode(u.RxGain), 1e-6f);
            Assert.True(u.SpurtStart); Assert.Equal(40, u.Length);
        }

        /// <summary>Feeds <paramref name="seconds"/> of a sine through the AGC; returns the last frame.</summary>
        private static float[] Run(VoiceAgc agc, float amp, float seconds)
        {
            float[] f = null;
            int frames = (int)(seconds / VoiceFormat.FrameSeconds);
            for (int k = 0; k < frames; k++) { f = SineFrame(amp, 440f, VoiceFormat.FrameSamples, k * VoiceFormat.FrameSamples); agc.Process(f, 0, f.Length); }
            return f;
        }

        [Test]
        public static void AgcLevelsQuietAndLoudVoicesToTheTarget()
        {
            // quiet mic: sine 0.03 = -33.5 dBFS RMS -> boosted +15.5 dB to -18
            var agc = new VoiceAgc { TargetDb = -18f };
            var f = Run(agc, 0.03f, 3f);
            Assert.Near(-18f, Db(f), 0.3f, "quiet voice levelled");
            Assert.Near(15.5f, agc.GainDb, 0.3f);
            // very quiet: capped at +18 dB
            agc = new VoiceAgc { TargetDb = -18f };
            f = Run(agc, 0.005f, 3f); // -49 dBFS
            Assert.Near(18f, agc.GainDb, 0.01f, "max boost");
            Assert.Near(-31f, Db(f), 0.3f);
            // loud: 0.7 sine = -6.1 dBFS RMS -> cut to -18, no clipping
            agc = new VoiceAgc { TargetDb = -18f };
            f = Run(agc, 0.7f, 3f);
            Assert.Near(-18f, Db(f), 0.3f, "loud voice levelled down");
            Assert.True(Peak(f) < 0.2f, "peak " + Peak(f));
            // disabled: unity (the limiter still guards)
            agc = new VoiceAgc { Enabled = false };
            f = Run(agc, 0.03f, 1f);
            Assert.Near(-33.5f, Db(f), 0.2f, "off = unchanged");
        }

        [Test]
        public static void AgcAttacksFastReleasesSlowlyAndNeverBoostsSilence()
        {
            var agc = new VoiceAgc { TargetDb = -18f };
            Run(agc, 0.03f, 3f); // settled at about +15.5 dB
            float settled = agc.GainDb;
            // silence / noise below the gate: gain held, and the frame is not boosted
            var noise = SineFrame(0.001f); // -63 dBFS
            float nIn = Db(noise);
            agc.Process(noise, 0, noise.Length);
            Assert.Near(settled, agc.GainDb, 1e-4f, "gain held during silence");
            Assert.True(Db(noise) <= nIn + 0.01f, "silence never boosted: " + Db(noise) + " vs " + nIn);
            for (int i = 0; i < 100; i++) { noise = SineFrame(0.001f); agc.Process(noise, 0, noise.Length); }
            Assert.Near(settled, agc.GainDb, 1e-4f, "4 s of silence: still held");
            // a sudden loud voice: the gain drops by most of the way within 0.2 s (attack 0.1 s)
            Run(agc, 0.5f, 0.2f);
            float want = -18f - VoiceDsp.ToDb(0.5f / (float)Math.Sqrt(2));
            Assert.True(agc.GainDb < want + 0.15f * (settled - want), $"fast attack: {agc.GainDb} (target {want})");
            // back to quiet: the gain rises slowly (release 1 s): after 0.4 s less than half way
            float low = agc.GainDb;
            Run(agc, 0.03f, 0.4f);
            Assert.True(agc.GainDb - low < 0.5f * (settled - low), $"slow release: {agc.GainDb} from {low} toward {settled}");
        }

        [Test]
        public static void AgcLimiterStopsClippingWithHeaderGain()
        {
            // a Steam frame near full scale with the sender's 400 % applied on the receiver: no sample over full scale,
            // and the limiter keeps peaks under the -1 dBFS ceiling (+ soft clip)
            var agc = new VoiceAgc { MaxCutDb = 0f }; // worst case: the AGC may not cut, only the limiter acts
            for (int k = 0; k < 20; k++)
            {
                var f = SineFrame(0.9f, 300f, VoiceFormat.FrameSamples, k * VoiceFormat.FrameSamples);
                VoiceRxGain.Apply(f, 0, f.Length, 4f);
                agc.Process(f, 0, f.Length);
                Assert.True(Peak(f) <= 1f, "never over full scale: " + Peak(f));
                if (k > 0) Assert.True(Peak(f) <= VoiceAgc.DbToLin(-1f) + 1e-3f, "under the ceiling: " + Peak(f));
            }
            Assert.True(agc.Limited >= 19, "limited frames " + agc.Limited);
        }

        [Test]
        public static void PlaybackBoostAndHeadroomLimiter()
        {
            // a levelled voice (-16 dBFS RMS) with the default +14 dB boost plays at -2 dBFS RMS in the mix bus
            var f = SineFrame((float)(Math.Sqrt(2) * VoiceAgc.DbToLin(-16f)));
            float g = VoicePlayback.Gain(1f, 1f, 1f, VoicePlayback.DefaultBoostDb);
            Assert.Near(14f, VoiceDsp.ToDb(g), 0.01f);
            var o = new float[f.Length];
            for (int i = 0; i < f.Length; i++) o[i] = VoicePlayback.Shape(f[i] * g);
            Assert.Near(-2f, Db(o), 0.05f, "boosted, still linear");
            // distance, per-player volume (0-400 %) and OutputVolume multiply; the boost is clamped
            Assert.Near(0.5f * 4f * 2f, VoicePlayback.Gain(0.5f, 4f, 2f, 0f), 1e-5f);
            Assert.Near(VoiceAgc.DbToLin(VoicePlayback.MaxBoostDb), VoicePlayback.Gain(1f, 1f, 1f, 99f), 1e-3f);
            Assert.Near(0f, VoicePlayback.Gain(-1f, 1f, 1f, 6f), 1e-6f);
            // the limiter: linear below 0.8 x headroom, never beyond the headroom, monotonic
            Assert.Near(1.5f, VoicePlayback.Shape(1.5f), 1e-6f, "above full scale is allowed in the mix bus");
            float prev = 0f;
            for (int i = 1; i <= 200; i++)
            {
                float y = VoicePlayback.Shape(i * 0.1f);
                Assert.True(y <= VoicePlayback.Headroom && y >= prev, "bounded and monotonic at " + i * 0.1f);
                prev = y;
            }
            Assert.Near(-VoicePlayback.Shape(3f), VoicePlayback.Shape(-3f), 1e-6f);
        }

        [Test]
        public static void DeviceOptionsKeepTheChoiceAndShowMissingDevices()
        {
            var devs = new[] { "Headset Mic", "USB Mic", "Headset Mic" };
            var labels = VoiceDeviceList.Options(devs, "", out int sel, out var names);
            Assert.Equal(3, labels.Count, "Default + 2 unique devices");
            Assert.Equal("Default", labels[0]);
            Assert.Equal("", names[0]);
            Assert.Equal(0, sel);
            VoiceDeviceList.Options(devs, "USB Mic", out sel, out names);
            Assert.Equal(2, sel);
            Assert.Equal("USB Mic", names[sel]);
            labels = VoiceDeviceList.Options(devs, "Unplugged Mic", out sel, out names);
            Assert.Equal(4, labels.Count);
            Assert.Equal(3, sel);
            Assert.Equal("Unplugged Mic (not found)", labels[sel]);
            Assert.Equal("Unplugged Mic", names[sel], "config keeps the real name");
            labels = VoiceDeviceList.Options(null, null, out sel, out names);
            Assert.Equal(1, labels.Count);
            Assert.Equal(0, sel);
        }
    }
}
