using ClimbTogether.Networking;

namespace ClimbTogether.Tests
{
    public static class PingTests
    {
        [Test]
        public static void BoardReplacesOldestPerOwner()
        {
            var b = new PingBoard<int> { MaxPerOwner = 3 };
            b.Add(1, 1, 10, 0, 8); b.Add(1, 2, 20, 1, 8); b.Add(2, 1, 99, 1.5, 8); b.Add(1, 3, 30, 2, 8);
            Assert.Equal(3, b.CountOf(1));
            b.Add(1, 4, 40, 3, 8); // replaces seq 1 (the oldest of owner 1), owner 2 untouched
            Assert.Equal(3, b.CountOf(1));
            Assert.Equal(1, b.CountOf(2));
            foreach (var e in b.Items) Assert.True(!(e.Owner == 1 && e.Seq == 1));
            Assert.Equal(4, b.Count);
        }

        [Test]
        public static void BoardExpiresAndRefreshes()
        {
            var b = new PingBoard<string> { MaxPerOwner = 2 };
            b.Add(0, 7, "a", 0, 8);
            b.Add(3, 1, "b", 5, 8);
            Assert.Equal(0, b.Prune(7.9));
            Assert.Equal(1, b.Prune(8.0)); // owner 0's ping expires at 8
            Assert.Equal(1, b.Count);
            b.Add(3, 1, "c", 12, 8);        // same owner+seq: refreshed, not duplicated
            Assert.Equal(1, b.Count);
            Assert.Equal("c", b.Items[0].Payload);
            Assert.Equal(0, b.Prune(19.9));
            Assert.Equal(1, b.RemoveOwner(3));
            Assert.Equal(0, b.Count);
        }

        [Test]
        public static void MaxPerOwnerOfOneKeepsNewest()
        {
            var b = new PingBoard<int> { MaxPerOwner = 1 };
            for (ushort i = 0; i < 5; i++) b.Add(2, i, i, i, 8);
            Assert.Equal(1, b.Count);
            Assert.Equal((ushort)4, b.Items[0].Seq);
        }

        [Test]
        public static void RateGateBurstThenRefill()
        {
            var g = new PingRateGate { Interval = 0.5, Burst = 3 };
            Assert.True(g.Allow(1, 0)); Assert.True(g.Allow(1, 0)); Assert.True(g.Allow(1, 0));
            Assert.True(!g.Allow(1, 0.1));
            Assert.True(g.Allow(2, 0.1));   // per peer
            Assert.True(g.Allow(1, 0.65));  // one token back after 0.5 s
            Assert.True(!g.Allow(1, 0.7));
        }

        [Test]
        public static void OnScreenPointStaysPut()
        {
            bool on = PingScreen.Place(500, 300, false, 1920, 1080, 40, out var x, out var y, out _);
            Assert.True(on);
            Assert.Near(500, x, 0.01f); Assert.Near(300, y, 0.01f);
        }

        [Test]
        public static void OffScreenClampsToEdge()
        {
            // far to the right, slightly up
            bool on = PingScreen.Place(5000, 400, false, 1920, 1080, 40, out var x, out var y, out var ang);
            Assert.True(!on);
            Assert.Near(1920 - 40, x, 0.01f);
            Assert.True(y < 540 && y > 400);
            Assert.True(ang < 0 && ang > -10); // pointing right, a bit up (GUI y down)
            // above the top edge
            on = PingScreen.Place(960, -3000, false, 1920, 1080, 40, out x, out y, out ang);
            Assert.True(!on);
            Assert.Near(40, y, 0.01f); Assert.Near(960, x, 0.01f); Assert.Near(-90, ang, 0.01f);
        }

        [Test]
        public static void BehindIsMirroredToEdge()
        {
            // behind the camera, projected to the left of centre → the target is really to the right
            bool on = PingScreen.Place(800, 540, true, 1920, 1080, 40, out var x, out var y, out var ang);
            Assert.True(!on);
            Assert.Near(1880, x, 0.01f); Assert.Near(540, y, 0.01f); Assert.Near(0, ang, 0.01f);
            // straight behind: bottom edge
            on = PingScreen.Place(960, 540, true, 1920, 1080, 40, out x, out y, out ang);
            Assert.True(!on);
            Assert.Near(1040, y, 0.01f); Assert.Near(90, ang, 0.01f);
        }

        [Test]
        public static void DistanceAndAlpha()
        {
            Assert.Equal("7 m", PingScreen.Distance(7.2f));
            Assert.Equal("142 m", PingScreen.Distance(141.6f));
            Assert.Equal("1.2 km", PingScreen.Distance(1234f));
            Assert.Equal("? m", PingScreen.Distance(float.NaN));
            Assert.Near(1f, PingScreen.Alpha(3, 0, 8), 0.001f);
            Assert.Near(0.5f, PingScreen.Alpha(7.5, 0, 8), 0.001f);
            Assert.Near(0f, PingScreen.Alpha(8, 0, 8), 0.001f);
            Assert.Near(0.5f, PingScreen.Alpha(0.06, 0, 8), 0.001f);
        }

        [Test]
        public static void DeathTextWording()
        {
            Assert.Equal("Alex fell to their death", DeathText.Compose("Alex", "falling", "the Mass"));
            Assert.Equal("Alex was killed by Spitter", DeathText.Compose("Alex", "ct-test", "Spitter"));
            Assert.Equal("Alex was killed by a Barnacle", DeathText.Compose("Alex", "barnacle", null));
            Assert.Equal("Alex died", DeathText.Compose("Alex", "", ""));
            Assert.Equal("Someone died", DeathText.Compose("", null, null));
            Assert.Equal("You fell to your death", DeathText.Compose(null, "falling", null));
            Assert.Equal("You were consumed by the Mass", DeathText.Compose(null, "deathfloor", null));
            Assert.Equal("You drowned", DeathText.Compose(null, "drowned", null));
            Assert.Equal("You died", DeathText.Compose(null, "", null));
        }
    }
}
