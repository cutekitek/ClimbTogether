using System;
using System.Text;

namespace ClimbTogether.Networking
{
    /// <summary>
    /// Reader matching <see cref="BitWriter"/>. Reading past the end does not throw: it sets <see cref="Overflow"/>
    /// and returns zeros, so a malformed packet can be rejected after parsing (check Overflow before applying).
    /// </summary>
    public sealed class BitReader
    {
        private byte[] _buf;
        private int _start, _bitPos, _bitEnd;

        public BitReader() { }
        public BitReader(byte[] data) { SetBuffer(data, 0, data.Length); }
        public BitReader(ArraySegment<byte> seg) { SetBuffer(seg.Array, seg.Offset, seg.Count); }

        public void SetBuffer(byte[] data, int offset, int count)
        {
            _buf = data; _start = offset; _bitPos = 0; _bitEnd = count * 8; Overflow = false;
        }

        public bool Overflow { get; private set; }
        public int BitsRemaining => Math.Max(0, _bitEnd - _bitPos);
        public int BitPosition => _bitPos;
        public bool AtEnd => _bitEnd - _bitPos < 8; // trailing padding bits are not data

        public uint ReadBits(int bits)
        {
            if (bits <= 0 || bits > 32) throw new ArgumentOutOfRangeException(nameof(bits));
            if (_bitPos + bits > _bitEnd) { Overflow = true; _bitPos = _bitEnd; return 0; }
            uint value = 0;
            for (int i = 0; i < bits;)
            {
                int byteIdx = _start + (_bitPos >> 3), bitOff = _bitPos & 7;
                int take = Math.Min(8 - bitOff, bits - i);
                uint chunk = ((uint)_buf[byteIdx] >> bitOff) & ((1u << take) - 1u);
                value |= chunk << i;
                _bitPos += take; i += take;
            }
            return value;
        }

        public bool ReadBool() => ReadBits(1) != 0;
        public byte ReadByte() => (byte)ReadBits(8);
        public ushort ReadUShort() => (ushort)ReadBits(16);
        public short ReadShort() => (short)ReadBits(16);
        public uint ReadUInt() => ReadBits(32);
        public int ReadInt() => (int)ReadBits(32);
        public ulong ReadULong() { ulong lo = ReadBits(32); ulong hi = ReadBits(32); return lo | (hi << 32); }
        public long ReadLong() => (long)ReadULong();
        public unsafe float ReadFloat() { uint v = ReadBits(32); return *(float*)&v; }
        public unsafe double ReadDouble() { ulong v = ReadULong(); return *(double*)&v; }

        public uint ReadVarUInt()
        {
            uint result = 0; int shift = 0;
            while (shift < 35)
            {
                uint b = ReadBits(8);
                result |= (b & 0x7F) << shift;
                if ((b & 0x80) == 0 || Overflow) return result;
                shift += 7;
            }
            Overflow = true; return 0;
        }

        public int ReadVarInt() { uint u = ReadVarUInt(); return (int)(u >> 1) ^ -(int)(u & 1); }

        public float ReadRanged(float min, float max, int bits)
        {
            uint maxQ = bits >= 32 ? uint.MaxValue : (1u << bits) - 1u;
            return min + (max - min) * (ReadBits(bits) / (float)maxQ);
        }

        public float ReadFixed(float precision) => ReadVarInt() * precision;
        public float ReadHalf() => Half.ToFloat((ushort)ReadBits(16));

        public string ReadString(int maxBytes = 512)
        {
            uint len = ReadVarUInt();
            if (len == 0) return string.Empty;
            if (len > maxBytes || len * 8 > BitsRemaining) { Overflow = true; return string.Empty; }
            var bytes = ReadBytes((int)len);
            return Encoding.UTF8.GetString(bytes);
        }

        public byte[] ReadBytes(int count)
        {
            if (count < 0 || count * 8 > BitsRemaining) { Overflow = true; _bitPos = _bitEnd; return Array.Empty<byte>(); }
            var a = new byte[count];
            if ((_bitPos & 7) == 0)
            {
                Buffer.BlockCopy(_buf, _start + (_bitPos >> 3), a, 0, count);
                _bitPos += count * 8;
            }
            else for (int i = 0; i < count; i++) a[i] = (byte)ReadBits(8);
            return a;
        }

        /// <summary>Varint length-prefixed blob (max 4 MiB).</summary>
        public byte[] ReadBlob(int maxBytes = 4 * 1024 * 1024)
        {
            uint len = ReadVarUInt();
            if (len > maxBytes) { Overflow = true; return Array.Empty<byte>(); }
            return ReadBytes((int)len);
        }

        public void AlignToByte() { int pad = (8 - (_bitPos & 7)) & 7; if (pad > 0) ReadBits(pad); }
    }
}
