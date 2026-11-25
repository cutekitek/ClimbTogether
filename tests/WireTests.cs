using ClimbTogether.Networking;

namespace ClimbTogether.Tests
{
    public static class WireTests
    {
        [Test]
        public static void BitsRoundTrip()
        {
            var w = new BitWriter(4);
            w.WriteBool(true); w.WriteBits(5, 3); w.WriteByte(200); w.WriteUInt(0xDEADBEEF); w.WriteVarInt(-123456);
            w.WriteVarUInt(300); w.WriteFloat(3.25f); w.WriteString("héllo"); w.WriteULong(0x0123456789ABCDEF);
            w.WriteRanged(0.5f, 0f, 1f, 10); w.WriteFixed(-12.34f, 0.01f); w.WriteHalf(1.5f);
            var r = new BitReader(w.ToArray());
            Assert.True(r.ReadBool()); Assert.Equal(5u, r.ReadBits(3)); Assert.Equal((byte)200, r.ReadByte());
            Assert.Equal(0xDEADBEEFu, r.ReadUInt()); Assert.Equal(-123456, r.ReadVarInt()); Assert.Equal(300u, r.ReadVarUInt());
            Assert.Equal(3.25f, r.ReadFloat()); Assert.Equal("héllo", r.ReadString()); Assert.Equal(0x0123456789ABCDEFUL, r.ReadULong());
            Assert.Near(0.5f, r.ReadRanged(0f, 1f, 10), 0.001f); Assert.Near(-12.34f, r.ReadFixed(0.01f), 0.0001f);
            Assert.Equal(1.5f, r.ReadHalf());
            Assert.True(!r.Overflow, "no overflow");
        }

        [Test]
        public static void OverflowIsFlaggedNotThrown()
        {
            var r = new BitReader(new byte[] { 1 });
            r.ReadUInt();
            Assert.True(r.Overflow);
        }

        [Test]
        public static void HalfSubnormals()
        {
            foreach (var f in new[] { 0f, 1f, -2.5f, 65504f, 6.1e-5f, 3.0e-5f, 1e-7f })
                Assert.Near(f, Half.ToFloat(Half.FromFloat(f)), System.Math.Abs(f) * 0.002f + 1e-7f, "half " + f);
        }

        [Test]
        public static void NetIdPacking()
        {
            var s = NetId.Static(1234, 0x7ABC);
            Assert.True(s.IsStatic); Assert.Equal((ushort)1234, s.LevelInstance); Assert.Equal(0x7ABCu, s.Index);
            var z = NetId.Static(0, 0);
            Assert.True(z.IsStatic && !z.IsNone); Assert.Equal(0u, z.Index);
            Assert.Equal(NetId.LevelInstanceKey(5000), NetId.Static(5000, 1).LevelInstance);
            var d = NetId.Dynamic(3, 99999);
            Assert.True(d.IsDynamic); Assert.Equal((byte)3, d.DynamicOwner); Assert.Equal(99999u, d.DynamicCounter);
        }
    }
}
