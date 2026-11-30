using System;
using ClimbTogether.Networking;

namespace ClimbTogether.Tests
{
    public static class VoiceTests
    {
        private static short[] Sine(int n, float freq, float amp, int rate = VoiceFormat.SampleRate)
        {
            var s = new short[n];
            for (int i = 0; i < n; i++) s[i] = VoiceDsp.ToPcm16((float)Math.Sin(2 * Math.PI * freq * i / rate) * amp);
            return s;
        }

        [Test]
        public static void AdpcmRoundTripKeepsTheSignal()
        {
            var enc = new ImaAdpcm();
            var pcm = Sine(VoiceFormat.FrameSamples * 3, 440f, 0.5f);
            var buf = new byte[ImaAdpcm.EncodedSize(VoiceFormat.FrameSamples)];
            var dec = new float[VoiceFormat.FrameSamples];
            Assert.Equal(323, buf.Length, "640 samples -> 323 bytes");
            double err = 0, sig = 0;
            for (int f = 0; f < 3; f++)
            {
                int n = enc.Encode(pcm, f * VoiceFormat.FrameSamples, VoiceFormat.FrameSamples, buf);
                Assert.Equal(buf.Length, n);
                int m = ImaAdpcm.Decode(buf, 0, n, dec);
                Assert.Equal(VoiceFormat.FrameSamples, m);
                if (f == 0) continue; // the step size adapts during the first frame
                for (int i = 0; i < m; i++)
                {
                    double x = pcm[f * VoiceFormat.FrameSamples + i] / 32768.0;
                    err += (dec[i] - x) * (dec[i] - x); sig += x * x;
                }
            }
            double snr = 10 * Math.Log10(sig / Math.Max(1e-12, err));
            Assert.True(snr > 20, "ADPCM SNR " + snr.ToString("F1") + " dB");
            Assert.Near(0.354f, VoiceDsp.Rms(dec, 0, VoiceFormat.FrameSamples), 0.03f, "RMS of a 0.5 sine");
        }

        [Test]
        public static void AdpcmFramesAreIndependentAndMalformedIsRejected()
        {
            var enc = new ImaAdpcm();
            var a = new byte[400]; var b = new byte[400];
            enc.Encode(Sine(640, 300f, 0.3f), 0, 640, a);
            int nb = enc.Encode(Sine(640, 300f, 0.3f), 0, 640, b);
            // decoding b alone (a lost) works and starts from b's own header
            var dec = new float[640];
            Assert.Equal(640, ImaAdpcm.Decode(b, 0, nb, dec));
            Assert.Equal(0, ImaAdpcm.Decode(b, 0, 2, dec), "shorter than the header");
            b[2] = 0x80 | 100; // step index out of range
            Assert.Equal(0, ImaAdpcm.Decode(b, 0, nb, dec));
            Assert.Equal(0, ImaAdpcm.Decode(new byte[600], 0, 600, new float[640]), "output too small");
        }

        [Test]
        public static void ResamplerConvertsRatesAndKeepsState()
        {
            var r = new VoiceResampler();
            var src = new float[480]; // 10 ms at 48 kHz
            var outBuf = new float[1000];
            int total = 0;
            for (int block = 0; block < 10; block++)
            {
                for (int i = 0; i < src.Length; i++) src[i] = (float)Math.Sin(2 * Math.PI * 200 * (block * 480 + i) / 48000.0);
                total += r.Process(src, src.Length, outBuf, 0, outBuf.Length, 48000.0 / 16000.0);
            }
            Assert.True(Math.Abs(total - 1600) <= 2, "48k->16k: 4800 in -> ~1600 out, got " + total);

            // pull mode 16k -> 48k with a constant source
            var p = new VoiceResampler();
            var dst = new float[960];
            p.Pull(dst, 0, dst.Length, 16000.0 / 48000.0, (buf, n) => { for (int i = 0; i < n; i++) buf[i] = 0.25f; return n; });
            Assert.Near(0.25f, dst[500], 1e-5f);
        }

        [Test]
        public static void JitterBufferPrefillsReordersAndConceals()
        {
            var jb = new VoiceJitterBuffer(4) { TargetFrames = 2, MaxFrames = 8 };
            float[] F(float v) => new[] { v, v, v, v };
            var outBuf = new float[4];
            jb.Push(10, F(0.1f), 4, true);
            jb.Read(outBuf, 4);
            Assert.Equal(0f, outBuf[3], "not playing before the prefill");
            jb.Push(12, F(0.3f), 4, false); // 11 is late / reordered
            Assert.True(jb.Playing, "prefill of 2 reached");
            Assert.Equal(1L, jb.Gaps);
            jb.Push(11, F(0.2f), 4, false); // arrives before its turn: used
            jb.Read(outBuf, 4); Assert.Near(0.1f, outBuf[3], 0.01f); // first frame fades in over its first samples
            jb.Read(outBuf, 4); Assert.Near(0.2f, outBuf[3], 0.01f);
            jb.Read(outBuf, 4); Assert.Near(0.3f, outBuf[3], 0.01f);
            // 13 lost, 14 queued -> 13 concealed
            jb.Push(14, F(0.4f), 4, false);
            jb.Read(outBuf, 4);
            Assert.Equal(1L, jb.Concealed);
            jb.Read(outBuf, 4); Assert.Near(0.4f, outBuf[0], 0.01f);
            // nothing left: underrun -> silence, stops playing
            jb.Read(outBuf, 4);
            Assert.Equal(0f, outBuf[0]);
            Assert.True(!jb.Playing);
            Assert.Equal(1L, jb.Underruns);
            // a frame older than the playout position is late once playing again
            jb.Push(20, F(0.5f), 4, true); jb.Push(21, F(0.5f), 4, false);
            jb.Push(15, F(0.9f), 4, false);
            Assert.Equal(1L, jb.Late);
        }

        [Test]
        public static void JitterBufferBoundsLatencyAndWraps()
        {
            var jb = new VoiceJitterBuffer(2) { TargetFrames = 2, MaxFrames = 4 };
            var f = new[] { 1f, 1f };
            ushort s = 65530;
            for (int i = 0; i < 10; i++) jb.Push(s++, f, 2, i == 0); // crosses 65535 -> 0
            Assert.True(jb.Queued <= 4, "queue trimmed to MaxFrames, got " + jb.Queued);
            Assert.True(jb.Skipped >= 6);
            Assert.Equal(0L, jb.Gaps, "wrap-around is not a gap");
        }

        [Test]
        public static void GateOpensAndHangs()
        {
            var g = new VoiceGate { ThresholdDb = -40f, HangFrames = 2 };
            Assert.True(!g.Feed(-60f, out _));
            Assert.True(g.Feed(-30f, out bool start) && start);
            Assert.True(g.Feed(-60f, out start) && !start);
            Assert.True(g.Feed(-60f, out _));
            Assert.True(!g.Feed(-60f, out _));
            Assert.Near(-6.02f, VoiceDsp.ToDb(0.5f), 0.01f);
        }

        [Test]
        public static void DistanceGainCurve()
        {
            Assert.Equal(1f, VoiceGain.Distance(1f, 40f, 1.5f));
            Assert.Equal(0f, VoiceGain.Distance(40f, 40f, 1.5f));
            Assert.Equal(0f, VoiceGain.Distance(100f, 40f, 1.5f));
            Assert.Near(0.5f, VoiceGain.Distance(21f, 40f, 1f), 0.001f, "linear midpoint");
            float a = VoiceGain.Distance(10f, 40f, 1.5f), b = VoiceGain.Distance(20f, 40f, 1.5f);
            Assert.True(a > b && b > 0f, "monotonic");
            Assert.Equal(0f, VoiceGain.Distance(float.NaN, 40f, 1.5f));
            Assert.True(Math.Abs(VoiceDsp.SoftClip(3f)) <= 1f && VoiceDsp.SoftClip(0.5f) == 0.5f);
        }

        private static VoicePeerState P(byte id, bool alive, float x, bool inRun = true, bool listening = true, uint muted = 0) =>
            new VoicePeerState { Peer = id, Alive = alive, InRun = inRun, Listening = listening, HasPos = true, X = x, MutedMask = muted };

        [Test]
        public static void RoutingRules()
        {
            Assert.Equal(VoiceRoute.Spatial, VoiceRouting.Decide(true, 40f, P(0, true, 0), P(1, true, 30)));
            Assert.Equal(VoiceRoute.Skip, VoiceRouting.Decide(true, 40f, P(0, true, 0), P(1, true, 50)), "out of range");
            Assert.Equal(VoiceRoute.Skip, VoiceRouting.Decide(false, 40f, P(0, true, 0), P(1, true, 1)), "voice off");
            Assert.Equal(VoiceRoute.Skip, VoiceRouting.Decide(true, 40f, P(0, true, 0), P(1, true, 1, listening: false)), "listener has voice off");
            Assert.Equal(VoiceRoute.Skip, VoiceRouting.Decide(true, 40f, P(2, true, 0), P(1, true, 1, muted: 1u << 2)), "muted by listener");
            Assert.Equal(VoiceRoute.Flat, VoiceRouting.Decide(true, 40f, P(0, true, 0), P(1, false, 500)), "dead listener hears everyone");
            Assert.Equal(VoiceRoute.Skip, VoiceRouting.Decide(true, 40f, P(0, false, 0), P(1, true, 1)), "dead speaker not heard by the living");
            Assert.Equal(VoiceRoute.Flat, VoiceRouting.Decide(true, 40f, P(0, false, 0), P(1, false, 900)), "dead to dead");
            Assert.Equal(VoiceRoute.Flat, VoiceRouting.Decide(true, 40f, P(0, false, 0, inRun: false), P(1, false, 0, inRun: false)), "lobby");
            Assert.Equal(VoiceRoute.Skip, VoiceRouting.Decide(true, 40f, P(0, true, 0), P(1, false, 0, inRun: false)), "listener loading");
            Assert.Equal(VoiceRoute.Skip, VoiceRouting.Decide(true, 40f, P(1, true, 0), P(1, true, 0)), "never to self");
        }

        [Test]
        public static void PlayerPrefsRoundTrip()
        {
            var p = new VoicePlayerPrefs();
            string k1 = VoicePlayerPrefs.KeyFor(76561198000000001UL, "Alex"), k2 = VoicePlayerPrefs.KeyFor(0, "Bo;b=x");
            Assert.Equal("s76561198000000001", k1);
            Assert.Equal("nBobx", k2);
            p.Set(k1, 1.5f, false); p.Set(k2, 9f, true); p.Set("nDefault", 1f, false);
            Assert.Equal(2, p.Count, "defaults are not stored");
            var q = VoicePlayerPrefs.Parse(p.Serialize() + ";garbage;x=abc,1");
            Assert.Near(1.5f, q.Get(k1).Volume, 0.001f);
            Assert.True(q.Get(k2).Muted);
            Assert.Near(2f, q.Get(k2).Volume, 0.001f, "clamped to 200 %");
            Assert.Near(1f, q.Get("unknown").Volume, 0.001f);
        }

        [Test]
        public static void VoiceMessagesRoundTrip()
        {
            var payload = new byte[323];
            for (int i = 0; i < payload.Length; i++) payload[i] = (byte)(i * 7);
            var w = new BitWriter();
            new VoiceFrameMsg { Speaker = 3, Seq = 65535, Codec = VoiceCodecId.Adpcm16k, SpurtStart = true, Route = VoiceRoute.Flat, Payload = payload, Length = payload.Length }.Write(w);
            Assert.True(w.ByteLength < NetConst.MaxUnreliablePayload, "frame fits the unreliable budget: " + w.ByteLength);
            var m = default(VoiceFrameMsg);
            var r = new BitReader(w.ToArray());
            m.Read(r);
            Assert.True(!r.Overflow);
            Assert.Equal((byte)3, m.Speaker); Assert.Equal((ushort)65535, m.Seq); Assert.Equal(VoiceRoute.Flat, m.Route);
            Assert.True(m.SpurtStart); Assert.Equal(323, m.Length); Assert.Equal(payload[100], m.Payload[100]);

            var w2 = new BitWriter();
            new VoiceUpMsg { Seq = 5, Codec = VoiceCodecId.Steam, Payload = new byte[1500], Length = 1500 }.Write(w2);
            var up = default(VoiceUpMsg);
            var r2 = new BitReader(w2.ToArray());
            up.Read(r2);
            Assert.True(r2.Overflow, "oversized payload is rejected");

            var w3 = new BitWriter();
            new VoiceSettingsMsg { Settings = new VoiceSessionSettings { Enabled = true, Range = 1000f, SteamCodec = true, Revision = 7 } }.Write(w3);
            var s = default(VoiceSettingsMsg);
            s.Read(new BitReader(w3.ToArray()));
            Assert.True(s.Settings.Enabled && s.Settings.SteamCodec);
            Assert.Equal(VoiceSessionSettings.MaxRange, s.Settings.Range, "range clamped");
        }
    }
}
