using System.Collections.Generic;
using System.Linq;
using ClimbTogether.Networking;

namespace ClimbTogether.Tests
{
    public static class MassTests
    {
        private static KeyValuePair<byte, bool> P(byte peer, bool alive) => new KeyValuePair<byte, bool>(peer, alive);

        [Test]
        public static void TeamBestNeverGoesDownAndTakesTheFurthestPlayer()
        {
            Assert.Near(0f, MassMath.TeamBest(0f, 0f, 0f), 1e-6f);
            Assert.Near(120f, MassMath.TeamBest(0f, 120f, 40f), 1e-6f, "host's own best");
            Assert.Near(5200f, MassMath.TeamBest(100f, 120f, 5200f), 1e-6f, "a client climbing ahead raises it");
            Assert.Near(5200f, MassMath.TeamBest(5200f, 120f, 30f), 1e-6f, "never goes down (client died / restarted travel)");
            Assert.Near(300f, MassMath.TeamBest(300f, float.NaN, float.PositiveInfinity), 1e-6f, "non-finite inputs ignored");
            Assert.Near(300f, MassMath.TeamBest(300f, -5f, -1f), 1e-6f, "negative inputs ignored");
            Assert.Near(10f, MassMath.TeamBest(float.NaN, 10f, 0f), 1e-6f, "a broken run best restarts from the inputs");
        }

        [Test]
        public static void ChamberLevelsAreAway()
        {
            Assert.True(!MassMath.IsAwayLevel(0), "NoLevel (0) is the world");
            Assert.True(!MassMath.IsAwayLevel(1));
            Assert.True(!MassMath.IsAwayLevel(0xFF7F), "the last world level id");
            Assert.True(MassMath.IsAwayLevel(0xFF80), "first per-player Rho chamber id");
            Assert.True(MassMath.IsAwayLevel(0xFFBF));
            Assert.True(MassMath.IsAwayLevel(0xFFC0), "bazaar chambers");
            Assert.True(MassMath.IsAwayLevel(0xFFFF));
        }

        [Test]
        public static void DeathWatchReportsEachDeathOnce()
        {
            var w = new MassMath.DeathWatch();
            Assert.Equal(0, w.Update(new[] { P(0, true), P(1, true) }).Count);
            var d = w.Update(new[] { P(0, true), P(1, false) }).ToList();
            Assert.Equal(1, d.Count); Assert.Equal((byte)1, d[0]);
            Assert.Equal(0, w.Update(new[] { P(0, true), P(1, false) }).Count, "still dead: not reported again");
            Assert.Equal(0, w.Update(new[] { P(0, true), P(1, true) }).Count, "respawn is not a death");
            d = w.Update(new[] { P(0, false), P(1, false) }).ToList();
            Assert.Equal(2, d.Count, "both die in the same frame");
        }

        [Test]
        public static void DeathWatchTreatsALeaverAsDeadAndIgnoresDeadJoiners()
        {
            var w = new MassMath.DeathWatch();
            w.Update(new[] { P(0, true), P(2, true) });
            var d = w.Update(new[] { P(0, true) }).ToList();
            Assert.Equal(1, d.Count); Assert.Equal((byte)2, d[0], "peer 2 left while alive");
            Assert.Equal(0, w.Update(new[] { P(0, true), P(3, false) }).Count, "first seen dead: nothing to forget");
            w.Reset();
            Assert.Equal(0, w.Update(new[] { P(0, false) }).Count, "after a reset (new run) nobody was alive before");
        }
    }
}
