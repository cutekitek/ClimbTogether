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
