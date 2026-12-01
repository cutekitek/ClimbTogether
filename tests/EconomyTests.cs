using System.Collections.Generic;
using ClimbTogether.Networking;
using R = ClimbTogether.Networking.EconomyMath.RespawnRefusal;

namespace ClimbTogether.Tests
{
    public static class EconomyTests
    {
        [Test]
        public static void MultiplierIsThePlayerCountTimesTheFactor()
        {
            Assert.Near(1f, EconomyMath.Multiplier(1, true, 1f), 1e-6f);
            Assert.Near(2f, EconomyMath.Multiplier(2, true, 1f), 1e-6f);
            Assert.Near(4f, EconomyMath.Multiplier(4, true, 1f), 1e-6f);
            Assert.Near(4f, EconomyMath.Multiplier(9, true, 1f), 1e-6f, "capped at MaxPlayers");
            Assert.Near(1f, EconomyMath.Multiplier(0, true, 1f), 1e-6f, "at least one player");
            Assert.Near(1f, EconomyMath.Multiplier(3, false, 1f), 1e-6f, "scaling off");
            Assert.Near(1.5f, EconomyMath.Multiplier(3, false, 1.5f), 1e-6f);
            Assert.Near(3f, EconomyMath.Multiplier(2, true, 1.5f), 1e-6f);
            Assert.Near(0.2f, EconomyMath.Multiplier(2, true, 0f), 1e-6f, "factor clamped to 0.1");
            Assert.Near(2f, EconomyMath.Multiplier(2, true, float.NaN), 1e-6f, "NaN factor = 1");
        }

        [Test]
        public static void OnlyGainsAreScaled()
        {
            Assert.Equal(6, EconomyMath.ApplyIncome(3, 2f));
            Assert.Equal(12, EconomyMath.ApplyIncome(3, 4f));
            Assert.Equal(-5, EconomyMath.ApplyIncome(-5, 4f), "spending is never scaled");
            Assert.Equal(0, EconomyMath.ApplyIncome(0, 4f));
            Assert.Equal(7, EconomyMath.ApplyIncome(7, 1f));
            Assert.Equal(2, EconomyMath.ApplyIncome(1, 1.5f), "half rounds away from zero");
            Assert.Equal(1, EconomyMath.ApplyIncome(1, 0.2f), "a gain stays a gain");
            Assert.Equal(3, EconomyMath.ApplyIncome(5, 0.5f));
        }

        [Test]
        public static void BankShareUndoesTheMultiplier()
        {
            Assert.Equal(10, EconomyMath.BankShare(20, 2f));
            Assert.Equal(4, EconomyMath.BankShare(13, 4f), "rounded up");
            Assert.Equal(20, EconomyMath.BankShare(20, 1f));
            Assert.Equal(0, EconomyMath.BankShare(0, 3f));
            Assert.Equal(1, EconomyMath.BankShare(1, 4f));
            // a pool built only from scaled gains banks exactly the unscaled income
            int income = 0, pool = 0;
            foreach (int gain in new[] { 1, 3, 5, 2 }) { income += gain; pool += EconomyMath.ApplyIncome(gain, 3f); }
            Assert.Equal(income, EconomyMath.BankShare(pool, 3f));
        }

        [Test]
        public static void RespawnRequestRules()
        {
            R Check(bool enabled = true, bool alive = true, float dist = 1f, bool breakroom = true, bool known = true, bool dead = true,
                    bool self = false, int pool = 10, int cost = 5, bool over = false, bool busy = false)
                => EconomyMath.CheckRespawn(enabled, alive, dist, 6f, breakroom, known, dead, self, pool, cost, over, busy);
            Assert.Equal(R.None, Check());
            Assert.Equal(R.Disabled, Check(enabled: false));
            Assert.Equal(R.RequesterDead, Check(alive: false));
            Assert.Equal(R.NotAtComputer, Check(dist: 6.5f));
            Assert.Equal(R.NotAtComputer, Check(dist: float.PositiveInfinity), "computer not found");
            Assert.Equal(R.NotABreakroom, Check(breakroom: false));
            Assert.Equal(R.TargetUnknown, Check(known: false));
            Assert.Equal(R.TargetAlive, Check(dead: false));
            Assert.Equal(R.TargetIsRequester, Check(self: true));
            Assert.Equal(R.CannotAfford, Check(pool: 4));
            Assert.Equal(R.None, Check(pool: 5), "exactly affordable");
            Assert.Equal(R.None, Check(pool: 0, cost: 0), "free");
            Assert.Equal(R.GameOver, Check(over: true));
            Assert.Equal(R.Busy, Check(busy: true));
            Assert.True(EconomyMath.Describe(R.CannotAfford, 5).Contains("5"));
        }

        [Test]
        public static void TeamPerksAreTheUnionOfAllPlayers()
        {
            var team = EconomyMath.TeamPerks(new List<IEnumerable<string>>
            {
                new[] { "Perk_A", "Perk_PheromoneGlands" },
                new[] { "Perk_U_T4_FunniestTimeline", "", null, "Perk_A" },
                null,
            });
            Assert.Equal(3, team.Count);
            Assert.True(team.Contains("Perk_PheromoneGlands") && team.Contains("Perk_U_T4_FunniestTimeline") && team.Contains("Perk_A"));
            Assert.Equal(0, EconomyMath.TeamPerks(null).Count);
        }

        [Test]
        public static void SpawnChecksUseAnyOwner()
        {
            var team = EconomyMath.TeamPerks(new List<IEnumerable<string>> { new string[0], new[] { "Perk_U_T4_FunniestTimeline" } });
            // SPT_Roaches entry 4: trueValue 110, falseValue 1 (a client owns the perk: the host rolls x110 too)
            Assert.Near(110f, EconomyMath.SpawnCheck(team, "Perk_U_T4_FunniestTimeline", 110f, 1f), 1e-6f);
            // Pheromone Glands entry 3 only spawns with the perk (false 0)
            Assert.Near(0f, EconomyMath.SpawnCheck(team, "Perk_PheromoneGlands", 1.2f, 0f), 1e-6f);
            Assert.Near(1f, EconomyMath.SpawnCheck(null, "Perk_X", 3f, 1f), 1e-6f);
            Assert.Near(1f, EconomyMath.SpawnCheck(team, "", 3f, 1f), 1e-6f);
            // two owners do not stack
            var both = EconomyMath.TeamPerks(new List<IEnumerable<string>> { new[] { "Perk_PheromoneGlands" }, new[] { "Perk_PheromoneGlands" } });
            Assert.Near(3f, EconomyMath.SpawnCheck(both, "Perk_PheromoneGlands", 3f, 1f), 1e-6f);
        }

        [Test]
        public static void MassBuffsUseTheStrongestPlayer()
        {
            Assert.Near(0.25f, EconomyMath.Strongest(new[] { 0f, 0.25f, 0.25f }), 1e-6f, "owners do not stack");
            Assert.Near(0.5f, EconomyMath.Strongest(new[] { 0.25f, 0.5f }), 1e-6f);
            Assert.Near(0f, EconomyMath.Strongest(new float[0]), 1e-6f);
            Assert.Near(0f, EconomyMath.Strongest(null), 1e-6f);
        }

        [Test]
        public static void PerkFlagsFollowTheOwners()
        {
            EconomyMath.FlagChanges(new HashSet<string> { "pacifyroaches", "roachlover" }, new HashSet<string>(), out var set, out var clear);
            Assert.Equal(2, set.Count); Assert.Equal(0, clear.Count);
            EconomyMath.FlagChanges(new HashSet<string>(), new HashSet<string> { "pacifyroaches", "roachlover" }, out set, out clear);
            Assert.Equal(0, set.Count); Assert.Equal(2, clear.Count);
            EconomyMath.FlagChanges(new HashSet<string> { "roachlover" }, new HashSet<string> { "pacifyroaches", "roachlover" }, out set, out clear);
            Assert.Equal(1, set.Count); Assert.Equal("pacifyroaches", clear[0]);
        }
    }
}
