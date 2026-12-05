using System.Collections.Generic;
using ClimbTogether.Networking;
using M = ClimbTogether.Networking.RespawnButtonMath;
using R = ClimbTogether.Networking.RespawnButtonMath.Refusal;

namespace ClimbTogether.Tests
{
    public static class RespawnButtonTests
    {
        private static List<M.DeadMate> Dead(params M.DeadMate[] d) => new List<M.DeadMate>(d);

        private static M.Plan Press(IList<M.DeadMate> dead, int pool, int cost, bool enabled = true, bool over = false,
                                    bool alive = true, float dist = 2f, bool terminal = true, byte only = M.AllTargets)
            => M.PlanPress(enabled, over, alive, dist, 6f, terminal, dead, pool, cost, only);

        [Test]
        public static void OnlyTheOldMethodsRespawnAutomatically()
        {
            Assert.True(!M.AutomaticBreakroomRespawn(RespawnMethod.ComputerButtonOnly), "default: button only");
            Assert.True(M.AutomaticBreakroomRespawn(RespawnMethod.WhenTeammateReachesBreakroom));
            Assert.True(M.AutomaticBreakroomRespawn(RespawnMethod.NextBreakroom));
            Assert.Equal(RespawnMethod.ComputerButtonOnly, default(RespawnMethod), "the enum default is the new rule");
        }

        [Test]
        public static void EveryTerminalOutsideChambersShowsTheButton()
        {
            Assert.True(M.ShowsButton(true, false), "any computer in a session");
            Assert.True(!M.ShowsButton(true, true), "per-player chamber: teammates cannot be placed there");
            Assert.True(!M.ShowsButton(false, false), "single player: no button");
            Assert.True(M.AllTargets != NetConst.InvalidPeer && M.AllTargets >= NetConst.MaxPlayers, "AllTargets is not a peer id");
        }

        [Test]
        public static void RespawnAllBringsBackEveryDeadTeammateLongestDeadFirst()
        {
            var p = Press(Dead(new M.DeadMate(1, 10f, false), new M.DeadMate(3, 40f, false), new M.DeadMate(2, 40f, false)), 30, 5);
            Assert.True(p.Ok);
            Assert.Equal("2,3,1", string.Join(",", p.Respawn), "longest dead first, then peer id");
            Assert.Equal(15, p.TotalCost);
            Assert.Equal(0, p.Unpaid.Count);
        }

        [Test]
        public static void ThePoolPaysForAsManyAsItCan()
        {
            var p = Press(Dead(new M.DeadMate(1, 5f, false), new M.DeadMate(2, 50f, false), new M.DeadMate(3, 20f, false)), 11, 5);
            Assert.True(p.Ok);
            Assert.Equal("2,3", string.Join(",", p.Respawn));
            Assert.Equal("1", string.Join(",", p.Unpaid));
            Assert.Equal(10, p.TotalCost);

            var none = Press(Dead(new M.DeadMate(1, 5f, false)), 4, 5);
            Assert.Equal(R.CannotAfford, none.Refusal);
            Assert.Equal(0, none.TotalCost);
            Assert.Equal("1", string.Join(",", none.Unpaid));

            var free = Press(Dead(new M.DeadMate(1, 5f, false), new M.DeadMate(2, 6f, false)), 0, 0);
            Assert.True(free.Ok, "cost 0 needs no roaches");
            Assert.Equal(2, free.Respawn.Count);
            Assert.Equal(0, free.TotalCost);

            var negative = Press(Dead(new M.DeadMate(1, 5f, false)), -3, 5);
            Assert.Equal(R.CannotAfford, negative.Refusal, "a negative pool pays nothing");
        }

        [Test]
        public static void PressRefusals()
        {
            var one = Dead(new M.DeadMate(1, 5f, false));
            Assert.Equal(R.Disabled, Press(one, 99, 5, enabled: false).Refusal);
            Assert.Equal(R.GameOver, Press(one, 99, 5, over: true).Refusal);
            Assert.Equal(R.RequesterDead, Press(one, 99, 5, alive: false).Refusal);
            Assert.Equal(R.NotAtComputer, Press(one, 99, 5, dist: 6.5f).Refusal);
            Assert.Equal(R.NotAtComputer, Press(one, 99, 5, dist: float.PositiveInfinity).Refusal, "no computer found there");
            Assert.Equal(R.NotAtComputer, Press(one, 99, 5, dist: float.NaN).Refusal);
            Assert.Equal(R.NotATerminal, Press(one, 99, 5, terminal: false).Refusal);
            Assert.Equal(R.NobodyDead, Press(Dead(), 99, 5).Refusal);
            Assert.Equal(R.NobodyDead, Press(null, 99, 5).Refusal);
            Assert.Equal(R.AlreadyRespawning, Press(Dead(new M.DeadMate(1, 5f, true)), 99, 5).Refusal);
            Assert.True(Press(one, 99, 5, dist: 6f).Ok, "6 m is still at the computer");
        }

        [Test]
        public static void BusyTeammatesAreSkippedAndNotCharged()
        {
            var p = Press(Dead(new M.DeadMate(1, 5f, true), new M.DeadMate(2, 3f, false)), 5, 5);
            Assert.True(p.Ok);
            Assert.Equal("2", string.Join(",", p.Respawn));
            Assert.Equal(5, p.TotalCost);
        }

        [Test]
        public static void OneChosenTeammate()
        {
            var dead = Dead(new M.DeadMate(1, 5f, false), new M.DeadMate(2, 50f, false));
            var p = Press(dead, 99, 5, only: 1);
            Assert.Equal("1", string.Join(",", p.Respawn));
            Assert.Equal(5, p.TotalCost);
            Assert.Equal(R.NobodyDead, Press(dead, 99, 5, only: 3).Refusal, "not dead / not listed (e.g. the requester)");
        }

        private static List<KeyValuePair<float, float>> Icons(params float[] xy)
        {
            var l = new List<KeyValuePair<float, float>>();
            for (int i = 0; i + 1 < xy.Length; i += 2) l.Add(new KeyValuePair<float, float>(xy[i], xy[i + 1]));
            return l;
        }

        [Test]
        public static void TheIconStaysOnTheDesktop()
        {
            // Nest break room ('NEST'): one full column; 0.3.12 put the icon at y -250, under the bottom edge
            M.IconSpot(Icons(-198f, -100f, -198f, -150f, -198f, -200f), 396f, 257f, out float x, out float y);
            Assert.Near(-98f, x, 0.01f, "next column to the right");
            Assert.Near(-100f, y, 0.01f, "top row");
            // Experimental Perks computer ('PG2'): under its only icon, as before
            M.IconSpot(Icons(-198.33f, -115.93f), 396f, 257f, out x, out y);
            Assert.Near(-198.33f, x, 0.01f);
            Assert.Near(-165.93f, y, 0.01f);
            // PIPE: a short right column ("Programs") and a full centre column: under "Programs", as before
            M.IconSpot(Icons(-64f, -64f, -198f, -100f, -198f, -150f, -198f, -200f), 396f, 257f, out x, out y);
            Assert.Near(-64f, x, 0.01f);
            Assert.Near(-114f, y, 0.01f);
            // empty desktop
            M.IconSpot(Icons(), 396f, 257f, out x, out y);
            Assert.Near(-64f, x, 0.01f);
            Assert.Near(-64f, y, 0.01f);
            // never overlapping, always inside, for a crowded desktop
            var crowded = Icons(-50f, -50f, -50f, -100f, -50f, -150f, -50f, -200f, -150f, -50f, -150f, -100f);
            M.IconSpot(crowded, 396f, 257f, out x, out y);
            Assert.True(x <= -50f && x >= -396f + 50f && y <= -40f && y >= -257f + 40f, $"inside: {x},{y}");
            foreach (var i in crowded) Assert.True(System.Math.Abs(i.Key - x) >= 90f || System.Math.Abs(i.Value - y) >= 45f, $"overlaps {i.Key},{i.Value}");
        }

        [Test]
        public static void CostLineTellsWhatThePoolCanPay()
        {
            Assert.Equal("Free", M.CostLine(2, 0, 0));
            Assert.Equal("Cost: 5 roaches (team has 9)", M.CostLine(1, 9, 5));
            Assert.Equal("Cost: 5 roaches each, 10 for 2 (team has 20)", M.CostLine(2, 20, 5));
            Assert.Equal("Cost: 5 roaches each, 15 for 3 (team has 12)\nEnough roaches for 2 of 3", M.CostLine(3, 12, 5));
            Assert.Equal("Cost: 5 roaches (team has 3)\nNot enough roaches", M.CostLine(1, 3, 5));
        }
    }
}
