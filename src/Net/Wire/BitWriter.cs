using System;
using System.Text;

namespace ClimbTogether.Networking
{
    public sealed class BitWriter
    {
        private byte[] _buf;
        private int _bitPos;

        public BitWriter(int capacityBytes = 1200) { _buf = new byte[Math.Max(16, capacityBytes)]; }

        public int BitLength => _bitPos;
        public int ByteLength => (_bitPos + 7) >> 3;
        public byte[] Buffer => _buf;
        public ArraySegment<byte> Segment => new ArraySegment<byte>(_buf, 0, ByteLength);

        public void Reset() { Array.Clear(_buf, 0, ByteLength); _bitPos = 0; }

        public byte[] ToArray()
        {
            var a = new byte[ByteLength];
            System.Buffer.BlockCopy(_buf, 0, a, 0, a.Length);
            return a;
        }

        private void Ensure(int extraBits)
        {
            int need = (_bitPos + extraBits + 7) >> 3;
            if (need <= _buf.Length) return;
            int n = _buf.Length * 2;
            while (n < need) n *= 2;
            Array.Resize(ref _buf, n);
        }

        public void WriteBits(uint value, int bits)
        {
            if (bits <= 0 || bits > 32) throw new ArgumentOutOfRangeException(nameof(bits));
            Ensure(bits);
            if (bits < 32) value &= (1u << bits) - 1u;
            for (int i = 0; i < bits;)
            {
                int byteIdx = _bitPos >> 3, bitOff = _bitPos & 7;
                int take = Math.Min(8 - bitOff, bits - i);
                uint chunk = (value >> i) & ((1u << take) - 1u);
                _buf[byteIdx] |= (byte)(chunk << bitOff);
                _bitPos += take; i += take;
            }
        }

        public void WriteBool(bool v) => WriteBits(v ? 1u : 0u, 1);
        public void WriteByte(byte v) => WriteBits(v, 8);
        public void WriteUShort(ushort v) => WriteBits(v, 16);
        public void WriteShort(short v) => WriteBits((ushort)v, 16);
        public void WriteUInt(uint v) => WriteBits(v, 32);
        public void WriteInt(int v) => WriteBits((uint)v, 32);
        public void WriteULong(ulong v) { WriteBits((uint)v, 32); WriteBits((uint)(v >> 32), 32); }
        public void WriteLong(long v) => WriteULong((ulong)v);

        public unsafe void WriteFloat(float v) { WriteBits(*(uint*)&v, 32); }
        public unsafe void WriteDouble(double v) { WriteULong(*(ulong*)&v); }

        public void WriteVarUInt(uint v)
        {
            do
            {
                uint b = v & 0x7F; v >>= 7;
                WriteBits(v != 0 ? (b | 0x80) : b, 8);
            } while (v != 0);
        }

        public void WriteVarInt(int v) => WriteVarUInt((uint)((v << 1) ^ (v >> 31)));

        public void WriteRanged(float v, float min, float max, int bits)
        {
            uint maxQ = bits >= 32 ? uint.MaxValue : (1u << bits) - 1u;
            float t = (v - min) / (max - min);
            if (t < 0f) t = 0f; else if (t > 1f) t = 1f;
            WriteBits((uint)Math.Round(t * maxQ), bits);
        }

        public void WriteFixed(float v, float precision) => WriteVarInt((int)Math.Round(v / precision));

        public void WriteHalf(float v) => WriteBits(Half.FromFloat(v), 16);

        public void WriteString(string s, int maxBytes = 512)
        {
            if (string.IsNullOrEmpty(s)) { WriteVarUInt(0); return; }
            var bytes = Encoding.UTF8.GetBytes(s);
            int len = Math.Min(bytes.Length, maxBytes);
            WriteVarUInt((uint)len);
            WriteBytes(bytes, 0, len);
        }

        public void WriteBytes(byte[] data, int offset, int count)
        {
            if ((_bitPos & 7) == 0)
            {
                Ensure(count * 8);
                System.Buffer.BlockCopy(data, offset, _buf, _bitPos >> 3, count);
                _bitPos += count * 8;
                return;
            }
            for (int i = 0; i < count; i++) WriteBits(data[offset + i], 8);
        }

        public void WriteBlob(byte[] data) { WriteVarUInt((uint)(data?.Length ?? 0)); if (data != null) WriteBytes(data, 0, data.Length); }
        public void WriteBlob(ArraySegment<byte> data) { WriteVarUInt((uint)data.Count); WriteBytes(data.Array, data.Offset, data.Count); }

        public void AlignToByte() { int pad = (8 - (_bitPos & 7)) & 7; if (pad > 0) WriteBits(0, pad); }
    }

    public static class Half
    {
        public static unsafe ushort FromFloat(float f)
        {
            uint x = *(uint*)&f;
            uint sign = (x >> 16) & 0x8000;
            int exp = (int)((x >> 23) & 0xFF) - 127 + 15;
            uint mant = x & 0x7FFFFF;
            if (exp <= 0)
            {
                if (exp < -10) return (ushort)sign;
                mant |= 0x800000;
                int shift = 14 - exp;
                return (ushort)(sign | (mant >> shift));
            }
            if (exp >= 31) return (ushort)(sign | 0x7C00 | (((x >> 23) & 0xFF) == 0xFF && mant != 0 ? 0x200u : 0u));
            return (ushort)(sign | ((uint)exp << 10) | (mant >> 13));
        }

        public static unsafe float ToFloat(ushort h)
        {
            uint sign = (uint)(h & 0x8000) << 16;
            int exp = (h >> 10) & 0x1F;
            uint mant = (uint)(h & 0x3FF);
            uint bits;
            if (exp == 0)
            {
                if (mant == 0) bits = sign;
                else
                {
                    exp = 1;
                    while ((mant & 0x400) == 0) { mant <<= 1; exp--; }
                    mant &= 0x3FF;
                    bits = sign | (uint)(exp - 15 + 127) << 23 | (mant << 13);
                }
            }
            else if (exp == 31) bits = sign | 0x7F800000 | (mant << 13);
            else bits = sign | (uint)(exp - 15 + 127) << 23 | (mant << 13);
            return *(float*)&bits;
        }
    }
}
