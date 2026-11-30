using System;

namespace ClimbTogether.Networking
{
    /// <summary>Codec of one voice frame (carried in every frame so mixed peers interoperate).</summary>
    public enum VoiceCodecId : byte
    {
        /// <summary>Pure-managed IMA-ADPCM, 16 kHz mono, 4 bits per sample (every peer can decode it).</summary>
        Adpcm16k = 1,
        /// <summary>Steam voice (Opus, SteamUser.ReadVoiceData): only peers with Steam running can decode it.</summary>
        Steam = 2,
    }

    /// <summary>Fixed voice format constants shared by capture, wire and playback.</summary>
    public static class VoiceFormat
    {
        public const int SampleRate = 16000;
        /// <summary>40 ms frames: 25 frames per second per speaker.</summary>
        public const int FrameSamples = 640;
        public const float FrameSeconds = FrameSamples / (float)SampleRate;
        /// <summary>Largest voice payload accepted on the wire (well under NetConst.MaxUnreliablePayload with headers).</summary>
        public const int MaxPayload = 1000;
    }

    /// <summary>
    /// IMA-ADPCM (the classic DVI/IMA step table). Each frame is self-contained: a 3-byte header (first sample as int16
    /// little-endian, step index) followed by one 4-bit code per remaining sample, low nibble first. A lost frame
    /// therefore never corrupts the next one. 640 samples → 3 + 320 = 323 bytes (64 kbit/s at 25 frames/s).
    /// The encoder carries its step index across frames (better quality at frame starts); the decoder needs nothing.
    /// </summary>
    public sealed class ImaAdpcm
    {
        private static readonly int[] IndexTable = { -1, -1, -1, -1, 2, 4, 6, 8, -1, -1, -1, -1, 2, 4, 6, 8 };

        private static readonly int[] StepTable =
        {
            7, 8, 9, 10, 11, 12, 13, 14, 16, 17, 19, 21, 23, 25, 28, 31, 34, 37, 41, 45, 50, 55, 60, 66, 73, 80, 88, 97,
            107, 118, 130, 143, 157, 173, 190, 209, 230, 253, 279, 307, 337, 371, 408, 449, 494, 544, 598, 658, 724, 796,
            876, 963, 1060, 1166, 1282, 1411, 1552, 1707, 1878, 2066, 2272, 2499, 2749, 3024, 3327, 3660, 4026, 4428,
            4871, 5358, 5894, 6484, 7132, 7845, 8630, 9493, 10442, 11487, 12635, 13899, 15289, 16818, 18500, 20350,
            22385, 24623, 27086, 29794, 32767,
        };

        public const int HeaderBytes = 3;

        private int _index;

        /// <summary>Encoded size of a frame of <paramref name="samples"/> samples.</summary>
        public static int EncodedSize(int samples) => samples <= 0 ? 0 : HeaderBytes + samples / 2; // (samples-1) nibbles, rounded up

        /// <summary>Bit 7 of the index byte: the last nibble is padding (odd number of codes).</summary>
        private const int PadFlag = 0x80;

        /// <summary>Number of samples a payload decodes to (0 if malformed).</summary>
        public static int DecodedSamples(byte[] src, int offset, int bytes) =>
            bytes < HeaderBytes ? 0 : 1 + (bytes - HeaderBytes) * 2 - ((src[offset + 2] & PadFlag) != 0 ? 1 : 0);

        public void Reset() => _index = 0;

        /// <summary>Encodes <paramref name="count"/> samples into <paramref name="dst"/>; returns the byte count.</summary>
        public int Encode(short[] pcm, int offset, int count, byte[] dst, int dstOffset = 0)
        {
            if (count <= 0) return 0;
            int size = EncodedSize(count);
            if (dst.Length - dstOffset < size) throw new ArgumentException("ADPCM output buffer too small");
            int predictor = pcm[offset];
            int index = _index;
            dst[dstOffset] = (byte)(predictor & 0xFF);
            dst[dstOffset + 1] = (byte)((predictor >> 8) & 0xFF);
            dst[dstOffset + 2] = (byte)index;
            int o = dstOffset + HeaderBytes;
            bool high = false;
            for (int i = 1; i < count; i++)
            {
                int step = StepTable[index];
                int diff = pcm[offset + i] - predictor;
                int code = 0;
                if (diff < 0) { code = 8; diff = -diff; }
                int vpdiff = step >> 3;
                if (diff >= step) { code |= 4; diff -= step; vpdiff += step; }
                step >>= 1;
                if (diff >= step) { code |= 2; diff -= step; vpdiff += step; }
                step >>= 1;
                if (diff >= step) { code |= 1; vpdiff += step; }
                predictor += (code & 8) != 0 ? -vpdiff : vpdiff;
                if (predictor > 32767) predictor = 32767; else if (predictor < -32768) predictor = -32768;
                index += IndexTable[code];
                if (index < 0) index = 0; else if (index > 88) index = 88;
                if (!high) { dst[o] = (byte)code; high = true; }
                else { dst[o] |= (byte)(code << 4); o++; high = false; }
            }
            if (high) { o++; dst[dstOffset + 2] |= PadFlag; }
            _index = index;
            return o - dstOffset;
        }

        /// <summary>Decodes a payload into float samples (-1..1). Returns the sample count (0 if malformed / too big).</summary>
        public static int Decode(byte[] src, int offset, int length, float[] dst)
        {
            if (length < HeaderBytes) return 0;
            int n = DecodedSamples(src, offset, length);
            if (n <= 0 || n > dst.Length) return 0;
            int predictor = (short)(src[offset] | (src[offset + 1] << 8));
            int index = src[offset + 2] & ~PadFlag;
            if (index > 88) return 0;
            dst[0] = predictor / 32768f;
            int s = 1;
            for (int b = offset + HeaderBytes; b < offset + length && s < n; b++)
            {
                for (int half = 0; half < 2 && s < n; half++)
                {
                    int code = half == 0 ? src[b] & 0x0F : src[b] >> 4;
                    int step = StepTable[index];
                    int vpdiff = step >> 3;
                    if ((code & 4) != 0) vpdiff += step;
                    if ((code & 2) != 0) vpdiff += step >> 1;
                    if ((code & 1) != 0) vpdiff += step >> 2;
                    predictor += (code & 8) != 0 ? -vpdiff : vpdiff;
                    if (predictor > 32767) predictor = 32767; else if (predictor < -32768) predictor = -32768;
                    index += IndexTable[code];
                    if (index < 0) index = 0; else if (index > 88) index = 88;
                    dst[s++] = predictor / 32768f;
                }
            }
            return s;
        }
    }

    /// <summary>Small DSP helpers (levels, conversion, clipping).</summary>
    public static class VoiceDsp
    {
        public static float Rms(float[] x, int offset, int count)
        {
            if (count <= 0) return 0f;
            double sum = 0;
            for (int i = 0; i < count; i++) { double v = x[offset + i]; sum += v * v; }
            return (float)Math.Sqrt(sum / count);
        }

        public static float Rms(short[] x, int offset, int count)
        {
            if (count <= 0) return 0f;
            double sum = 0;
            for (int i = 0; i < count; i++) { double v = x[offset + i] / 32768.0; sum += v * v; }
            return (float)Math.Sqrt(sum / count);
        }

        /// <summary>Level in dBFS (-120 for silence).</summary>
        public static float ToDb(float rms) => rms <= 1e-6f ? -120f : 20f * (float)Math.Log10(rms);

        public static short ToPcm16(float v)
        {
            float s = v * 32767f;
            if (s > 32767f) return 32767;
            if (s < -32768f) return -32768;
            return (short)Math.Round(s);
        }

        /// <summary>Gentle saturation above ±0.8 so gains up to 2x (200 % volume) never wrap or hard-clip.</summary>
        public static float SoftClip(float v)
        {
            const float knee = 0.8f;
            float a = Math.Abs(v);
            if (a <= knee) return v;
            float over = (a - knee) / (1f - knee);
            float y = knee + (1f - knee) * (float)Math.Tanh(over);
            return v < 0 ? -y : y;
        }
    }

    /// <summary>
    /// Streaming linear resampler (any rate to any rate) with state across calls, used for microphone capture
    /// (device rate → 16 kHz) and on the audio thread (16 kHz → output rate).
    /// </summary>
    public sealed class VoiceResampler
    {
        private double _t;     // fractional position between _a and _b
        private float _a, _b;
        private bool _primed;

        public void Reset() { _t = 0; _a = _b = 0f; _primed = false; _ci = _cn = 0; }

        /// <summary>
        /// Converts input samples to output samples. Produces as many outputs as the input allows; returns the count
        /// written (bounded by dst capacity). <paramref name="step"/> = inRate / outRate.
        /// </summary>
        public int Process(float[] src, int srcCount, float[] dst, int dstOffset, int dstCapacity, double step)
        {
            int written = 0, i = 0;
            if (!_primed)
            {
                if (srcCount < 1) return 0;
                _a = src[0]; _b = src[0]; i = 1; _primed = true;
                if (srcCount > 1) { _b = src[1]; i = 2; } else return 0;
            }
            while (written < dstCapacity)
            {
                while (_t >= 1.0)
                {
                    if (i >= srcCount) return written;
                    _t -= 1.0; _a = _b; _b = src[i++];
                }
                dst[dstOffset + written++] = _a + (_b - _a) * (float)_t;
                _t += step;
            }
            // remaining input is dropped only if dst is full; callers size dst for the whole input
            return written;
        }

        /// <summary>
        /// Pull mode: produce exactly <paramref name="count"/> outputs, pulling input one block at a time from
        /// <paramref name="pull"/> (which fills a buffer and returns the count it wrote; always the full request).
        /// </summary>
        public void Pull(float[] dst, int offset, int count, double step, Func<float[], int, int> pull)
        {
            if (!_primed) { _a = NextIn(pull); _b = NextIn(pull); _t = 0; _primed = true; }
            for (int k = 0; k < count; k++)
            {
                while (_t >= 1.0) { _t -= 1.0; _a = _b; _b = NextIn(pull); }
                dst[offset + k] = _a + (_b - _a) * (float)_t;
                _t += step;
            }
        }

        private readonly float[] _cache = new float[128];
        private int _ci, _cn;

        private float NextIn(Func<float[], int, int> pull)
        {
            if (_ci >= _cn)
            {
                _cn = pull(_cache, _cache.Length);
                _ci = 0;
                if (_cn <= 0) { _cn = 0; return 0f; }
            }
            return _cache[_ci++];
        }
    }
}
