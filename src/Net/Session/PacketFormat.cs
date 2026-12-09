using System;
using System.Collections.Generic;
using ClimbTogether.Networking.Transport;

namespace ClimbTogether.Networking.Session
{
    internal static class PacketFormat
    {
        public const int HeaderBytes = 4;
        public const byte FlagReliable = 1;
        public const int UnreliablePacketBudget = 1200;
        public const int ReliablePacketBudget = 256 * 1024;

        public static void WriteHeader(BitWriter w, bool reliable)
        {
            w.WriteUShort(NetConst.Magic);
            w.WriteByte(NetConst.ProtocolVersion);
            w.WriteByte(reliable ? FlagReliable : (byte)0);
        }

        public static bool InTarget(TargetKind kind, byte targetPeer, byte sender, byte candidate)
        {
            switch (kind)
            {
                case TargetKind.All: return true;
                case TargetKind.Others: return candidate != sender;
                case TargetKind.Host: return candidate == NetConst.HostPeer;
                case TargetKind.Peer: return candidate == targetPeer;
                case TargetKind.AllExcept: return candidate != targetPeer;
                default: return false;
            }
        }
    }

    internal readonly struct BlockContext : IEquatable<BlockContext>
    {
        public readonly byte Origin;
        public readonly TargetKind Kind;
        public readonly byte TargetPeer;
        public readonly uint TimeMs;

        public BlockContext(byte origin, TargetKind kind, byte targetPeer, uint timeMs)
        {
            Origin = origin; Kind = kind; TargetPeer = targetPeer; TimeMs = timeMs;
        }

        public double SentTime => TimeMs / 1000.0;
        public bool Equals(BlockContext o) => Origin == o.Origin && Kind == o.Kind && TargetPeer == o.TargetPeer && TimeMs == o.TimeMs;
        public override bool Equals(object obj) => obj is BlockContext o && Equals(o);
        public override int GetHashCode() => Origin | ((int)Kind << 8) | (TargetPeer << 16) ^ (int)TimeMs;
    }

    internal sealed class OutStream
    {
        private readonly bool _reliable;
        private readonly int _budget;
        private readonly BitWriter _w = new BitWriter(1400);
        private readonly List<byte[]> _ready = new List<byte[]>();
        private bool _hasContext;
        private BlockContext _ctx;
        private int _messages;

        public OutStream(bool reliable)
        {
            _reliable = reliable;
            _budget = reliable ? PacketFormat.ReliablePacketBudget : PacketFormat.UnreliablePacketBudget;
        }

        public bool IsEmpty => _messages == 0 && _ready.Count == 0;

        public void Append(in BlockContext ctx, ushort id, byte[] payload, int offset, int length)
        {
            int worst = 12 + 10 + length;
            if (_messages > 0 && _w.ByteLength + worst > _budget) Cut();
            if (_w.ByteLength == 0) { PacketFormat.WriteHeader(_w, _reliable); _hasContext = false; }
            if (!_hasContext || !_ctx.Equals(ctx))
            {
                _w.WriteVarUInt(0);
                _w.WriteByte(ctx.Origin);
                _w.WriteByte((byte)ctx.Kind);
                _w.WriteByte(ctx.TargetPeer);
                _w.WriteVarUInt(ctx.TimeMs);
                _ctx = ctx; _hasContext = true;
            }
            _w.WriteVarUInt(id + 1u);
            _w.WriteVarUInt((uint)length);
            if (length > 0) _w.WriteBytes(payload, offset, length);
            _messages++;
        }

        private void Cut()
        {
            if (_messages > 0) _ready.Add(_w.ToArray());
            _w.Reset();
            _messages = 0;
            _hasContext = false;
        }

        public int Flush(ITransport t, int connectionId, out int packets)
        {
            int bytes = 0;
            packets = _ready.Count;
            for (int i = 0; i < _ready.Count; i++)
            {
                var p = _ready[i];
                bytes += p.Length;
                t.Send(connectionId, new ArraySegment<byte>(p), _reliable);
            }
            _ready.Clear();
            if (_messages > 0)
            {
                int n = _w.ByteLength;
                bytes += n;
                packets++;
                t.Send(connectionId, new ArraySegment<byte>(_w.Buffer, 0, n), _reliable);
            }
            _w.Reset();
            _messages = 0;
            _hasContext = false;
            return bytes;
        }

        public void Clear() { _w.Reset(); _ready.Clear(); _messages = 0; _hasContext = false; }
    }

    internal struct PacketCursor
    {
        private readonly byte[] _buf;
        private int _pos;
        private readonly int _end;
        public bool Ok;

        public PacketCursor(ArraySegment<byte> seg) { _buf = seg.Array; _pos = seg.Offset; _end = seg.Offset + seg.Count; Ok = true; }

        public int Position => _pos;
        public int Remaining => _end - _pos;
        public bool AtEnd => _pos >= _end;

        public byte ReadByte()
        {
            if (_pos >= _end) { Ok = false; return 0; }
            return _buf[_pos++];
        }

        public ushort ReadUShort() { int lo = ReadByte(); int hi = ReadByte(); return (ushort)(lo | (hi << 8)); }

        public uint ReadVarUInt()
        {
            uint result = 0;
            for (int shift = 0; shift < 35; shift += 7)
            {
                byte b = ReadByte();
                if (!Ok) return 0;
                result |= (uint)(b & 0x7F) << shift;
                if ((b & 0x80) == 0) return result;
            }
            Ok = false; return 0;
        }

        public void Skip(int n) { if (n < 0 || n > Remaining) { Ok = false; _pos = _end; } else _pos += n; }
    }

    internal sealed class RateLimiter
    {
        private struct Bucket { public double Tokens; public double Last; }
        private readonly Dictionary<ushort, Bucket> _buckets = new Dictionary<ushort, Bucket>();

        public bool Allow(ushort id, int ratePerSecond, double now)
        {
            if (ratePerSecond <= 0) return true;
            if (!_buckets.TryGetValue(id, out var b)) b = new Bucket { Tokens = ratePerSecond, Last = now };
            b.Tokens = Math.Min(ratePerSecond, b.Tokens + Math.Max(0, now - b.Last) * ratePerSecond);
            b.Last = now;
            bool ok = b.Tokens >= 1.0;
            if (ok) b.Tokens -= 1.0;
            _buckets[id] = b;
            return ok;
        }
    }
}
