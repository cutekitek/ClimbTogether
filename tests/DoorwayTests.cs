using System.Collections.Generic;
using System.Linq;
using ClimbTogether.Networking;

namespace ClimbTogether.Tests
{
    public static class DoorwayTests
    {
        private static readonly Vec3 X = new Vec3(1, 0, 0), Y = new Vec3(0, 1, 0), Z = new Vec3(0, 0, 1);

        private static List<Vec3> Box(float cx, float cy, float cz, float hx, float hy, float hz)
        {
            var l = new List<Vec3>();
            for (int i = 0; i < 8; i++)
                l.Add(new Vec3(cx + ((i & 1) != 0 ? hx : -hx), cy + ((i & 2) != 0 ? hy : -hy), cz + ((i & 4) != 0 ? hz : -hz)));
            return l;
        }

        /// <summary>A 2 m wide, 2.5 m high, 0.1 m thick door in the plane z = 0, centred at (0, 1.25, 0).</summary>
        private static Doorway Door()
        {
            Assert.True(DoorwayRule.Build(X, Y, Z, Box(0, 1.25f, 0, 1f, 1.25f, 0.05f), null, out var d), "door-sized");
            return d;
        }

        private static DoorwayPlayer P(byte peer, float x, float y, float z, bool alive = true, bool known = true) =>
            new DoorwayPlayer(peer, alive, known, new Vec3(x, y, z));

        [Test]
        public static void BuildFindsTheThinAxisAndRejectsSmallPanels()
        {
            var d = Door();
            Assert.Equal(2, d.Thin, "thickness along z");
            Assert.Near(1f, d.Half.X, 1e-4f);
            Assert.True(!DoorwayRule.Build(X, Y, Z, Box(0, 0, 0, 0.1f, 0.15f, 0.02f), null, out _), "a switch handle is not a door");
            Assert.True(!DoorwayRule.Build(X, Y, Z, Box(0, 0, 0, 2f, 0.2f, 0.02f), null, out _), "a 4 m x 0.4 m strip is not passable");
            Assert.True(DoorwayRule.Build(X, Y, Z, Box(0, 0, 0, 1.5f, 0.05f, 1.5f), null, out var hatch), "a floor hatch");
            Assert.Equal(1, hatch.Thin, "a hatch's normal is vertical");
        }

        [Test]
        public static void SweepGrowsTheDoorwayButKeepsThePanelNormal()
        {
            // a rollup door that is open 2.4 m above its closed pose: the opening below is swept by the panel
            Assert.True(DoorwayRule.Build(X, Y, Z, Box(0, 1.25f, 0, 1f, 1.25f, 0.05f), Box(0, 3.65f, 0, 1f, 1.25f, 0.05f), out var d));
            Assert.Equal(2, d.Thin);
            Assert.Near(2.45f, d.Center.Y, 1e-3f);
            Assert.True(DoorwayRule.InDoorway(d, new Vec3(0, 4f, 0)), "under the raised panel");
            // a swinging door (open 90 degrees): the sweep is deep along the normal, the normal stays z
            Assert.True(DoorwayRule.Build(X, Y, Z, Box(0, 1.25f, 0, 1f, 1.25f, 0.05f), Box(-1f, 1.25f, 1f, 0.05f, 1.25f, 1f), out var swing));
            Assert.Equal(2, swing.Thin);
            Assert.True(DoorwayRule.InDoorway(swing, new Vec3(-0.5f, 1f, 1.5f)), "in the swing arc");
        }

        [Test]
        public static void InDoorwayUsesDepthAndSideMargins()
        {
            var d = Door();
            Assert.True(DoorwayRule.InDoorway(d, new Vec3(0, 1, 0)), "in the opening");
            Assert.True(DoorwayRule.InDoorway(d, new Vec3(0, 1, 1.2f)), "right in front of the panel (depth margin)");
            Assert.True(!DoorwayRule.InDoorway(d, new Vec3(0, 1, 1.5f)), "1.5 m in front is clear");
            Assert.True(DoorwayRule.InDoorway(d, new Vec3(1.3f, 1, 0)), "at the frame (side margin)");
            Assert.True(!DoorwayRule.InDoorway(d, new Vec3(1.6f, 1, 0)), "beside the frame (the switch)");
            Assert.True(!DoorwayRule.InDoorway(d, new Vec3(0, 3.5f, 0)), "above the lintel");
        }

        [Test]
        public static void SidesAndTheFarSideVolume()
        {
            var d = Door();
            Assert.Equal(1, DoorwayRule.SideOf(d, new Vec3(0, 1, 3)));
            Assert.Equal(-1, DoorwayRule.SideOf(d, new Vec3(0, 1, -3)));
            Assert.Equal(0, DoorwayRule.SideOf(d, new Vec3(0, 1, 0.5f)), "plane band");
            Assert.True(DoorwayRule.NearDoor(d, new Vec3(5, 1, -15)), "behind the door, within 20 m / 8 m");
            Assert.True(!DoorwayRule.NearDoor(d, new Vec3(0, 1, -25)), "too far behind");
            Assert.True(!DoorwayRule.NearDoor(d, new Vec3(12, 1, -3)), "off to the side (another room)");
            Assert.Equal(1, DoorwayRule.PresserSide(d, new Vec3(0, 1, 0.2f), new Vec3(1.6f, 1.2f, 2f)), "presser in the band: the switch decides");
            Assert.Equal(0, DoorwayRule.PresserSide(d, null, new Vec3(1.6f, 1.2f, 0f)), "both ambiguous");
        }

        [Test]
        public static void CheckRefusesDoorwayAndFarSideOnly()
        {
            var d = Door();
            int side = DoorwayRule.PresserSide(d, new Vec3(1.8f, 1, 2), null);   // presser at the switch, +z side
            Assert.Equal(DoorwayBlock.InDoorway, DoorwayRule.Check(d, P(1, 0, 1, 0.3f), side));
            Assert.Equal(DoorwayBlock.FarSide, DoorwayRule.Check(d, P(1, 0, 1, -4), side), "shut out behind the door");
            Assert.Equal(DoorwayBlock.None, DoorwayRule.Check(d, P(1, 0, 1, 4), side), "same side as the presser");
            Assert.Equal(DoorwayBlock.None, DoorwayRule.Check(d, P(1, 0, 1, -40), side), "far away: not this door's business");
            Assert.Equal(DoorwayBlock.None, DoorwayRule.Check(d, P(1, 0, 1, 0.3f, alive: false), side), "dead players never block");
            Assert.Equal(DoorwayBlock.None, DoorwayRule.Check(d, P(1, 0, 1, 0.3f, known: false), side), "unknown position never blocks");
            Assert.Equal(DoorwayBlock.None, DoorwayRule.Check(d, P(1, 0, 1, -4), 0), "presser side unknown: doorway test only");
            Assert.Equal(DoorwayBlock.InDoorway, DoorwayRule.Check(d, P(1, 0, 1, 0.3f), 0));
        }

        [Test]
        public static void BlockersListsEveryoneInTheWayAndThenNobody()
        {
            var d = Door();
            var presser = new Vec3(1.8f, 1, 2);
            var players = new[] { P(0, 1.8f, 1, 2), P(1, 0, 1, 0.2f), P(2, -2, 1, -6), P(3, 0, 1, 0.1f, alive: false) };
            var b = DoorwayRule.Blockers(d, players, presser, null);
            Assert.Equal(2, b.Count);
            Assert.True(b.Any(k => k.Key == 1 && k.Value == DoorwayBlock.InDoorway));
            Assert.True(b.Any(k => k.Key == 2 && k.Value == DoorwayBlock.FarSide));
            // after both walked through to the presser's side the switch works
            var later = new[] { P(0, 1.8f, 1, 2), P(1, 0, 1, 3f), P(2, -1, 1, 5), P(3, 0, 1, 0.1f, alive: false) };
            Assert.Equal(0, DoorwayRule.Blockers(d, later, presser, null).Count);
            // a presser standing in the doorway blocks themself
            Assert.Equal(DoorwayBlock.InDoorway, DoorwayRule.Blockers(d, new[] { P(0, 0, 1, 0) }, new Vec3(0, 1, 0), null)[0].Value);
        }

        [Test]
        public static void WaitTexts()
        {
            Assert.Equal("Wait — Alex is still in the doorway", DoorwayRule.WaitText(new[] { "Alex" }, null));
            Assert.Equal("Wait — Alex and Bo are still in the doorway; Cy would be left behind on the other side",
                DoorwayRule.WaitText(new[] { "Alex", "Bo" }, new[] { "Cy" }));
            Assert.Equal("Wait — you are still in the doorway", DoorwayRule.WaitText(new[] { "you" }, new string[0]));
            Assert.Equal("", DoorwayRule.WaitText(null, null));
        }

        [Test]
        public static void RotatedFrames()
        {
            // the same door turned 45 degrees around y
            float s = 0.70710678f;
            var ax = new Vec3(s, 0, -s); var az = new Vec3(s, 0, s);
            var pts = new List<Vec3>();
            foreach (var p in Box(0, 1.25f, 0, 1f, 1.25f, 0.05f)) pts.Add(ax * p.X + Y * p.Y + az * p.Z);
            Assert.True(DoorwayRule.Build(ax, Y, az, pts, null, out var d));
            Assert.Equal(2, d.Thin);
            Assert.True(DoorwayRule.InDoorway(d, az * 1.0f + Y * 1f), "1 m in front along the rotated normal");
            Assert.Equal(-1, DoorwayRule.SideOf(d, az * -3f + Y * 1f));
        }
    }
}
