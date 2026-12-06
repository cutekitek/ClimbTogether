using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace ClimbTogether.Networking
{
    public enum VoiceInputMode : byte { VoiceActivity = 0, PushToTalk = 1, Off = 2 }

    public sealed class VoiceGate
    {
        public float ThresholdDb = -42f;
        public int HangFrames = 10;
        private int _hang;
        public bool Open { get; private set; }

        public bool Feed(float levelDb, out bool spurtStart)
        {
            bool was = Open;
            if (levelDb >= ThresholdDb) { _hang = HangFrames; Open = true; }
            else if (_hang > 0) { _hang--; Open = true; }
            else Open = false;
            spurtStart = Open && !was;
            return Open;
        }

        public void Reset() { _hang = 0; Open = false; }
    }

    public static class VoiceGain
    {
        public const float NearDistance = 2f;

        public static float Distance(float d, float range, float rolloff)
        {
            if (float.IsNaN(d)) return 0f;
            if (range <= NearDistance) return d <= range ? 1f : 0f;
            if (d <= NearDistance) return 1f;
            if (d >= range) return 0f;
            float t = (d - NearDistance) / (range - NearDistance);
            return (float)Math.Pow(1f - t, Math.Max(0.1f, rolloff));
        }
    }

    public struct VoicePeerState
    {
        public byte Peer;
        public bool Listening;
        public bool InRun;
        public bool Alive;
        public bool HasPos;
        public float X, Y, Z;
        public uint MutedMask;
    }

    public enum VoiceRoute : byte
    {
        Skip = 0,
        Spatial = 1,
        Flat = 2,
    }

    public static class VoiceRouting
    {
        public const float RangeMargin = 3f;

        public static VoiceRoute Decide(bool voiceOn, float range, in VoicePeerState speaker, in VoicePeerState listener)
        {
            if (!voiceOn || speaker.Peer == listener.Peer || !listener.Listening) return VoiceRoute.Skip;
            if (speaker.Peer < 32 && (listener.MutedMask & (1u << speaker.Peer)) != 0) return VoiceRoute.Skip;
            if (!speaker.InRun && !listener.InRun) return VoiceRoute.Flat;
            if (speaker.InRun != listener.InRun) return VoiceRoute.Skip;
            if (!speaker.Alive) return listener.Alive ? VoiceRoute.Skip : VoiceRoute.Flat;
            if (!listener.Alive) return VoiceRoute.Flat;
            if (!speaker.HasPos || !listener.HasPos) return VoiceRoute.Skip;
            float dx = speaker.X - listener.X, dy = speaker.Y - listener.Y, dz = speaker.Z - listener.Z;
            float d2 = dx * dx + dy * dy + dz * dz;
            float r = range + RangeMargin;
            return d2 <= r * r ? VoiceRoute.Spatial : VoiceRoute.Skip;
        }
    }

    public sealed class VoicePlayerPrefs
    {
        public struct Entry { public float Volume; public bool Muted; }

        public const float MaxVolume = 4f;
        private readonly Dictionary<string, Entry> _map = new Dictionary<string, Entry>(StringComparer.Ordinal);

        public int Count => _map.Count;

        public static string KeyFor(ulong steamId, string name) =>
            steamId != 0 ? "s" + steamId.ToString(CultureInfo.InvariantCulture) : "n" + Clean(name ?? "");

        private static string Clean(string s)
        {
            var sb = new StringBuilder(Math.Min(s.Length, 32));
            foreach (char c in s)
            {
                if (sb.Length >= 32) break;
                if (c == ';' || c == '=' || c == ',' || char.IsControl(c)) continue;
                sb.Append(c);
            }
            return sb.ToString().Trim();
        }

        public Entry Get(string key) => _map.TryGetValue(key, out var e) ? e : new Entry { Volume = 1f, Muted = false };

        public void Set(string key, float volume, bool muted)
        {
            if (float.IsNaN(volume)) volume = 1f;
            volume = Math.Max(0f, Math.Min(MaxVolume, volume));
            if (Math.Abs(volume - 1f) < 0.005f && !muted) _map.Remove(key);
            else _map[key] = new Entry { Volume = volume, Muted = muted };
        }

        public string Serialize()
        {
            var keys = new List<string>(_map.Keys);
            keys.Sort(StringComparer.Ordinal);
            var sb = new StringBuilder();
            foreach (var k in keys)
            {
                var e = _map[k];
                if (sb.Length > 0) sb.Append(';');
                sb.Append(k).Append('=').Append(e.Volume.ToString("0.##", CultureInfo.InvariantCulture)).Append(',').Append(e.Muted ? '1' : '0');
            }
            return sb.ToString();
        }

        public static VoicePlayerPrefs Parse(string s)
        {
            var p = new VoicePlayerPrefs();
            if (string.IsNullOrEmpty(s)) return p;
            foreach (var part in s.Split(';'))
            {
                int eq = part.IndexOf('=');
                if (eq <= 0) continue;
                string key = part.Substring(0, eq).Trim();
                var vals = part.Substring(eq + 1).Split(',');
                if (key.Length == 0 || vals.Length < 1) continue;
                if (!float.TryParse(vals[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float v)) continue;
                bool muted = vals.Length > 1 && vals[1].Trim() == "1";
                p.Set(key, v, muted);
            }
            return p;
        }
    }

    public struct VoiceSessionSettings
    {
        public bool Enabled;
        public float Range;
        public bool SteamCodec;
        public uint Revision;

        public const float MinRange = 5f, MaxRange = 200f, DefaultRange = 40f;

        public static float ClampRange(float r) => float.IsNaN(r) ? DefaultRange : Math.Max(MinRange, Math.Min(MaxRange, r));
    }

    [NetMessage(MsgIds.VoiceBase + 0, RateLimit = 60)]
    public struct VoiceUpMsg : INetMessage
    {
        public ushort Seq;
        public VoiceCodecId Codec;
        public bool SpurtStart;
        public byte RxGain;
        public byte[] Payload;
        public int Length;

        public void Write(BitWriter w)
        {
            w.WriteUShort(Seq); w.WriteByte((byte)Codec); w.WriteBool(SpurtStart); w.WriteByte(RxGain);
            w.WriteVarUInt((uint)Length); w.AlignToByte(); w.WriteBytes(Payload, 0, Length);
        }

        public void Read(BitReader r)
        {
            Seq = r.ReadUShort(); Codec = (VoiceCodecId)r.ReadByte(); SpurtStart = r.ReadBool(); RxGain = r.ReadByte();
            uint n = r.ReadVarUInt();
            if (n > VoiceFormat.MaxPayload) { Payload = Array.Empty<byte>(); Length = 0; r.ReadBytes(int.MaxValue / 16); return; }
            r.AlignToByte(); Payload = r.ReadBytes((int)n); Length = Payload.Length;
        }
    }

    [NetMessage(MsgIds.VoiceBase + 1, HostOnly = true, RateLimit = 250)]
    public struct VoiceFrameMsg : INetMessage
    {
        public byte Speaker;
        public ushort Seq;
        public VoiceCodecId Codec;
        public bool SpurtStart;
        public byte RxGain;
        public VoiceRoute Route;
        public byte[] Payload;
        public int Length;

        public void Write(BitWriter w)
        {
            w.WriteByte(Speaker); w.WriteUShort(Seq); w.WriteByte((byte)Codec); w.WriteBool(SpurtStart); w.WriteBits((uint)Route, 2); w.WriteByte(RxGain);
            w.WriteVarUInt((uint)Length); w.AlignToByte(); w.WriteBytes(Payload, 0, Length);
        }

        public void Read(BitReader r)
        {
            Speaker = r.ReadByte(); Seq = r.ReadUShort(); Codec = (VoiceCodecId)r.ReadByte(); SpurtStart = r.ReadBool();
            Route = (VoiceRoute)r.ReadBits(2); RxGain = r.ReadByte();
            uint n = r.ReadVarUInt();
            if (n > VoiceFormat.MaxPayload) { Payload = Array.Empty<byte>(); Length = 0; r.ReadBytes(int.MaxValue / 16); return; }
            r.AlignToByte(); Payload = r.ReadBytes((int)n); Length = Payload.Length;
        }
    }

    [NetMessage(MsgIds.VoiceBase + 2, HostOnly = true, RateLimit = 20)]
    public struct VoiceSettingsMsg : INetMessage
    {
        public VoiceSessionSettings Settings;

        public void Write(BitWriter w)
        {
            w.WriteBool(Settings.Enabled); w.WriteHalf(Settings.Range); w.WriteBool(Settings.SteamCodec); w.WriteVarUInt(Settings.Revision);
        }

        public void Read(BitReader r)
        {
            Settings.Enabled = r.ReadBool(); Settings.Range = VoiceSessionSettings.ClampRange(r.ReadHalf());
            Settings.SteamCodec = r.ReadBool(); Settings.Revision = r.ReadVarUInt();
        }
    }

    [NetMessage(MsgIds.VoiceBase + 3, RateLimit = 10)]
    public struct VoiceClientStateMsg : INetMessage
    {
        public bool Listening;
        public bool CanSteam;
        public bool MicOn;
        public VoiceInputMode Mode;
        public uint MutedMask;

        public void Write(BitWriter w)
        {
            w.WriteBool(Listening); w.WriteBool(CanSteam); w.WriteBool(MicOn); w.WriteBits((uint)Mode, 2); w.WriteVarUInt(MutedMask);
        }

        public void Read(BitReader r)
        {
            Listening = r.ReadBool(); CanSteam = r.ReadBool(); MicOn = r.ReadBool(); Mode = (VoiceInputMode)r.ReadBits(2);
            MutedMask = r.ReadVarUInt();
        }
    }

    [NetMessage(MsgIds.VoiceBase + 4, HostOnly = true, RateLimit = 30)]
    public struct VoiceTalkMsg : INetMessage
    {
        public uint Speaking, Listening, MicOn;

        public void Write(BitWriter w) { w.WriteVarUInt(Speaking); w.WriteVarUInt(Listening); w.WriteVarUInt(MicOn); }
        public void Read(BitReader r) { Speaking = r.ReadVarUInt(); Listening = r.ReadVarUInt(); MicOn = r.ReadVarUInt(); }
    }
}
