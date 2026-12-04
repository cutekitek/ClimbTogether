using ClimbTogether.Networking;

namespace ClimbTogether.Tests
{
    public static class AreaTests
    {
        [Test]
        public static void ChamberRangesAreSeparate()
        {
            for (uint id = 1; id < 5000; id += 7)
            {
                ushort l = AreaRules.PrivateChamberLevel(id);
                Assert.True(AreaRules.IsChamberLevel(l), "private chamber level is a chamber level");
                Assert.True(AreaRules.IsPrivateChamberLevel(l), "in the private range");
                Assert.True(l >= 0xFF80 && l < 0xFFC0, "below the bazaar range");
            }
            Assert.True(AreaRules.IsChamberLevel(0xFFC5) && !AreaRules.IsPrivateChamberLevel(0xFFC5), "bazaar level");
            Assert.True(!AreaRules.IsChamberLevel(0) && !AreaRules.IsChamberLevel(3000), "world levels");
            Assert.Equal(AreaRules.PrivateChamberLevel(1234), AreaRules.PrivateChamberLevel(1234), "same loader, same level on every machine");
        }

        [Test]
        public static void SameAreaRules()
        {
            ushort chamber = AreaRules.PrivateChamberLevel(42), other = AreaRules.PrivateChamberLevel(43);
            if (other == chamber) other = (ushort)(chamber ^ 1);
            Assert.True(AreaRules.SameArea(12, 340), "two players in the world (any levels)");
            Assert.True(AreaRules.SameArea(0, 17), "no level yet counts as the world");
            Assert.True(!AreaRules.SameArea(12, chamber), "world vs chamber");
            Assert.True(!AreaRules.SameArea(chamber, 12), "chamber vs world");
            Assert.True(AreaRules.SameArea(chamber, chamber), "same chamber");
            Assert.True(!AreaRules.SameArea(chamber, other), "two different chambers");
            Assert.True(!AreaRules.SameArea(0xFFC1, chamber), "bazaar vs Rho chamber");
            Assert.Equal(AreaRules.World, AreaRules.AreaOf(55));
            Assert.Equal(chamber, AreaRules.AreaOf(chamber));
        }

        [Test]
        public static void Notices()
        {
            ushort chamber = AreaRules.PrivateChamberLevel(42);
            Assert.Equal(null, AreaRules.Notice("Bob", 10, 11), "moving between world levels says nothing");
            Assert.Equal("Bob went into a Rho chamber (another area)", AreaRules.Notice("Bob", 10, chamber));
            Assert.Equal("Bob came back from a Rho chamber", AreaRules.Notice("Bob", chamber, 12));
            Assert.Equal("Bob went into the bazaar (another area)", AreaRules.Notice("Bob", 10, 0xFFC3));
            Assert.Equal(null, AreaRules.Notice("Bob", chamber, chamber));
        }
    }
}
