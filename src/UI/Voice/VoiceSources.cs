using System;
using System.Collections.Generic;
using System.IO;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.UI.Voice
{
    /// <summary>A capture backend. PCM sources deliver 16 kHz mono floats; the Steam source delivers Steam voice packets.</summary>
    internal interface IVoiceSource
    {
        string Name { get; }
        VoiceCodecId Codec { get; }
        bool Start();
        void Stop();
        /// <summary>PCM sources: appends new 16 kHz samples. Steam: returns false (use <see cref="SteamVoiceSource.ReadPacket"/>).</summary>
        bool Poll(List<float> into16k);
    }

    /// <summary>Unity Microphone (fallback capture, any player). Device rate → 16 kHz with the streaming resampler.</summary>
    internal sealed class MicSource : IVoiceSource
    {
        private string _device;
        private AudioClip _clip;
        private int _rate, _readPos;
        private float[] _tmp = new float[4096];
        private float[] _out = new float[4096];
        private readonly VoiceResampler _rs = new VoiceResampler();

        private readonly string _wanted;

        /// <param name="device">Device name (Microphone.devices); null or empty = the system default device.</param>
        public MicSource(string device) { _wanted = string.IsNullOrEmpty(device) ? null : device; }

        public string Name => "microphone '" + (string.IsNullOrEmpty(_device) ? "default" : _device) + "' " + _rate + " Hz";
        public VoiceCodecId Codec => VoiceCodecId.Adpcm16k;
        public static bool Recording(string dev) { try { return Microphone.IsRecording(string.IsNullOrEmpty(dev) ? null : dev); } catch { return false; } }

        public bool Start()
        {
            _device = _wanted;
            if (Microphone.devices == null || Microphone.devices.Length == 0) { CtLog.Warn("[Voice] no microphone found"); return false; }
            if (_device != null && Array.IndexOf(Microphone.devices, _device) < 0)
            {
                CtLog.Warn($"[Voice] microphone '{_device}' not found, using the default device");
                _device = null;
            }
            Microphone.GetDeviceCaps(_device, out int min, out int max);
            _rate = VoiceFormat.SampleRate;
            if (min != 0 || max != 0) _rate = Mathf.Clamp(_rate, min, max);
            _clip = Microphone.Start(_device, true, 1, _rate);
            if (_clip == null) return false;
            _rate = _clip.frequency;
            _readPos = 0;
            _rs.Reset();
            return true;
        }

        public void Stop()
        {
            try { Microphone.End(_device); } catch { }
            if (_clip != null) UnityEngine.Object.Destroy(_clip);
            _clip = null;
        }

        public bool Poll(List<float> into)
        {
            if (_clip == null) return false;
            int pos = Microphone.GetPosition(_device);
            int len = _clip.samples;
            int n = (pos - _readPos + len) % len;
            if (n <= 0) return true;
            if (n > len / 2) { _readPos = pos; return true; } // stalled (frame hitch): skip rather than send stale audio
            while (n > 0)
            {
                int chunk = Mathf.Min(n, Mathf.Min(_tmp.Length, len - _readPos));
                var buf = chunk == _tmp.Length ? _tmp : new float[chunk];
                _clip.GetData(buf, _readPos);
                int need = (int)Math.Ceiling(chunk * (double)VoiceFormat.SampleRate / _rate) + 4;
                if (_out.Length < need) _out = new float[need];
                int w = _rs.Process(buf, chunk, _out, 0, _out.Length, _rate / (double)VoiceFormat.SampleRate);
                for (int i = 0; i < w; i++) into.Add(_out[i]);
                _readPos = (_readPos + chunk) % len;
                n -= chunk;
            }
            return true;
        }
    }

    /// <summary>
    /// Dev / test source in place of the microphone: a tone (or beeps, or silence) generated in real time at 16 kHz.
    /// Never touches an audio device.
    /// </summary>
    internal sealed class SyntheticSource : IVoiceSource
    {
        public enum Pattern { Tone, Beeps, Silence }
        public Pattern Kind = Pattern.Tone;
        public float Freq = 440f, Amp = 0.3f;
        private double _phase, _t, _last;

        public string Name => $"synthetic {Kind} {Freq:0} Hz amp {Amp:0.##}";
        public VoiceCodecId Codec => VoiceCodecId.Adpcm16k;
        public bool Start() { _last = Time.realtimeSinceStartupAsDouble; return true; }
        public void Stop() { }

        public bool Poll(List<float> into)
        {
            double now = Time.realtimeSinceStartupAsDouble;
            int n = (int)((now - _last) * VoiceFormat.SampleRate);
            if (n <= 0) return true;
            if (n > VoiceFormat.SampleRate / 2) n = VoiceFormat.SampleRate / 2;
            _last += n / (double)VoiceFormat.SampleRate;
            double step = 2 * Math.PI * Freq / VoiceFormat.SampleRate;
            for (int i = 0; i < n; i++)
            {
                _t += 1.0 / VoiceFormat.SampleRate;
                bool on = Kind == Pattern.Tone || (Kind == Pattern.Beeps && (_t % 1.2) < 0.6);
                into.Add(on ? (float)Math.Sin(_phase) * Amp : 0f);
                _phase += step;
                if (_phase > 2 * Math.PI) _phase -= 2 * Math.PI;
            }
            return true;
        }
    }

    /// <summary>Steam voice: SteamUser.VoiceRecord + ReadVoiceDataBytes (Opus). Decoding needs Steam too.</summary>
    internal sealed class SteamVoiceSource : IVoiceSource
    {
        public string Name => "Steam voice";
        public VoiceCodecId Codec => VoiceCodecId.Steam;

        public bool Start()
        {
            if (!SteamVoice.Available) return false;
            Steamworks.SteamUser.VoiceRecord = true;
            return true;
        }

        public void Stop()
        {
            try { if (SteamVoice.Available && Steamworks.SteamUser.VoiceRecord) Steamworks.SteamUser.VoiceRecord = false; } catch { }
        }

        public bool Poll(List<float> into) => false;

        /// <summary>The compressed voice gathered since the last call (null when none).</summary>
        public byte[] ReadPacket()
        {
            if (!Steamworks.SteamUser.HasVoiceData) return null;
            return Steamworks.SteamUser.ReadVoiceDataBytes();
        }
    }

    internal static class SteamVoice
    {
        /// <summary>Steam is running in this process (never with -ct-nosteam).</summary>
        public static bool Available
        {
            get
            {
                if (CtConfig.NoSteam) return false;
                try { return Steamworks.SteamClient.IsValid; } catch { return false; }
            }
        }

        public static bool Recording { get { try { return Available && Steamworks.SteamUser.VoiceRecord; } catch { return false; } } }

        private static readonly MemoryStream _out = new MemoryStream(65536);

        /// <summary>Steam packet → 16 kHz mono floats. Returns the sample count (0 on failure / no Steam).</summary>
        public static int Decode(byte[] data, int length, float[] dst)
        {
            if (!Available || data == null || length <= 0) return 0;
            try
            {
                if (Steamworks.SteamUser.SampleRate != VoiceFormat.SampleRate) Steamworks.SteamUser.SampleRate = VoiceFormat.SampleRate;
                byte[] src = data;
                if (length != data.Length) { src = new byte[length]; Array.Copy(data, src, length); }
                _out.Position = 0; _out.SetLength(0);
                int bytes = Steamworks.SteamUser.DecompressVoice(src, _out);
                if (bytes <= 0) return 0;
                var buf = _out.GetBuffer();
                int n = Math.Min(bytes / 2, dst.Length);
                for (int i = 0; i < n; i++) dst[i] = (short)(buf[2 * i] | (buf[2 * i + 1] << 8)) / 32768f;
                return n;
            }
            catch (Exception e) { CtLog.Debug("[Voice] Steam decode: " + e.Message); return 0; }
        }
    }
}
