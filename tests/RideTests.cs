using System.Linq;
using ClimbTogether.Networking;

namespace ClimbTogether.Tests
{
    public static class RideTests
    {
        private static RideMath.Rider R(string n, bool alive, bool known, bool inside) => new RideMath.Rider(n, alive, known, inside);

        [Test]
        public static void RideWaitsForEveryLivingPlayerOutside()
        {
            var missing = RideMath.Missing(new[] { R("Host", true, true, true), R("Client", true, true, false), R("Bob", true, false, true) });
            Assert.True(missing.SequenceEqual(new[] { "Client", "Bob" }), "outside and unknown players are waited for: " + string.Join(",", missing));
            Assert.True(RideMath.Missing(new[] { R("Host", true, true, true), R("Dead", false, true, false), R("Gone", false, false, false) }).Count == 0,
                "dead / spectating players are never waited for");
            Assert.True(RideMath.Missing(null).Count == 0);
            Assert.True(RideMath.WaitText("tram", new[] { "A", "B" }) == "The tram won't move yet: waiting for A, B to get in");
            Assert.True(RideMath.WaitText("service elevator", new[] { "A" }, "fall", "get past it") == "The service elevator won't fall yet: waiting for A to get past it");
        }

        [Test]
        public static void PastRuleCountsPlayersAtOrBeyondTheZone()
        {
            Assert.True(RideMath.IsPast(13f, 8.5f, 0.75f), "in the zone");
            Assert.True(RideMath.IsPast(40f, 8.5f, 0.75f), "far ahead (next level)");
            Assert.True(RideMath.IsPast(8f, 8.5f, 0.75f), "on the near face, inside the margin");
            Assert.True(!RideMath.IsPast(0f, 8.5f, 0.75f), "still in or under the elevator");
            Assert.True(!RideMath.IsPast(float.NaN, 8.5f, 0.75f));
        }

        [Test]
        public static void HostTimelineIsExtrapolatedUntilItFinishes()
        {
            Assert.Near(12.5f, RideMath.HostElapsedNow(12f, 0.5f, false), 1e-5f);
            Assert.Near(12f, RideMath.HostElapsedNow(12f, 3f, true), 1e-5f, "finished: frozen");
            Assert.Near(17f, RideMath.HostElapsedNow(12f, 60f, false), 1e-5f, "a lost report is extrapolated 5 s at most");
            Assert.Near(0f, RideMath.HostElapsedNow(float.NaN, -1f, false), 1e-5f);
        }

        [Test]
        public static void ClientCatchesUpWithoutJumping()
        {
            Assert.Near(1f, RideMath.CatchUpSpeed(10f, 9.9f, false, false), 1e-5f, "inside the dead band");
            Assert.Near(1.5f, RideMath.CatchUpSpeed(10f, 9.5f, false, false), 1e-5f, "a little behind: a little faster");
            Assert.Near(RideMath.MaxCatchUpSpeed, RideMath.CatchUpSpeed(10f, 8.5f, false, false), 1e-5f, "capped");
            Assert.Near(RideMath.FastForwardSpeed, RideMath.CatchUpSpeed(12f, 3f, false, false), 1e-5f, "level loaded late: fast-forward");
            Assert.Near(RideMath.FinishedFastForwardSpeed, RideMath.CatchUpSpeed(25f, 3f, true, false), 1e-5f, "late joiner, ride over: faster still");
            Assert.Near(0.75f, RideMath.CatchUpSpeed(10f, 10.5f, false, false), 1e-5f, "ahead: slower");
            Assert.Near(RideMath.MinSlowSpeed, RideMath.CatchUpSpeed(0f, 10f, false, false), 1e-5f, "never below the minimum");
            Assert.Near(1f, RideMath.CatchUpSpeed(40f, 3f, true, true), 1e-5f, "finished here: normal speed");
            Assert.True(RideMath.CatchUpSpeed(30f, 29.95f, true, false) > 1f, "host done, almost there: never stalls");
            Assert.Near(1f, RideMath.CatchUpSpeed(float.NaN, 1f, false, false), 1e-5f);
        }
    }
}
