using System;
using System.Collections.Generic;

namespace ClimbTogether.Networking
{
    /// <summary>
    /// Unity-free economy rules (unit-tested): the roach income multiplier, the run-end bank share, the computer respawn
    /// check and the combination rule of the host-run perk effects.
    /// </summary>
    public static class EconomyMath
    {
        public const float MinFactor = 0.1f, MaxFactor = 10f;

        /// <summary>Income multiplier: the player count (when scaling is on) times the host's extra factor.</summary>
        public static float Multiplier(int players, bool scaleByPlayers, float factor)
        {
            if (float.IsNaN(factor) || float.IsInfinity(factor)) factor = 1f;
            factor = Math.Max(MinFactor, Math.Min(MaxFactor, factor));
            int n = scaleByPlayers ? Math.Max(1, Math.Min(NetConst.MaxPlayers, players)) : 1;
            return n * factor;
        }

        /// <summary>A roach income of <paramref name="amount"/> after the multiplier: gains only (spending, refunds of
        /// spending and zero pass unchanged), rounded half away from zero, never below 1 for a gain.</summary>
        public static int ApplyIncome(int amount, float multiplier)
        {
            if (amount <= 0 || multiplier == 1f) return amount;
            double v = Math.Round(amount * (double)multiplier, MidpointRounding.AwayFromZero);
            if (v > int.MaxValue / 2) v = int.MaxValue / 2;
            return Math.Max(1, (int)v);
        }

        /// <summary>The run roaches a player banks at the end of the run: the shared pool divided by the multiplier
        /// (rounded up), so the save's roach bank gets what it got before income was multiplied.</summary>
        public static int BankShare(int run, float multiplier)
        {
            if (run <= 0) return run;
            if (multiplier <= 1f) return run;
            return (int)Math.Ceiling(run / (double)multiplier - 1e-9);
        }

        public enum RespawnRefusal { None, Disabled, RequesterDead, NotAtComputer, NotABreakroom, TargetAlive, TargetUnknown, TargetIsRequester, CannotAfford, GameOver, Busy }

        /// <summary>Host check of a computer respawn request (the facts are gathered by the caller).</summary>
        public static RespawnRefusal CheckRespawn(bool enabled, bool requesterAlive, float requesterDistance, float maxDistance,
                                                  bool computerInBreakroom, bool targetKnown, bool targetDead, bool targetIsRequester,
                                                  int pool, int cost, bool gameOver, bool targetAlreadyRespawning)
        {
            if (!enabled) return RespawnRefusal.Disabled;
            if (gameOver) return RespawnRefusal.GameOver;
            if (targetIsRequester) return RespawnRefusal.TargetIsRequester;
            if (!requesterAlive) return RespawnRefusal.RequesterDead;
            if (!(requesterDistance <= maxDistance)) return RespawnRefusal.NotAtComputer;   // also: no computer found there
            if (!computerInBreakroom) return RespawnRefusal.NotABreakroom;
            if (!targetKnown) return RespawnRefusal.TargetUnknown;
            if (!targetDead) return RespawnRefusal.TargetAlive;
            if (targetAlreadyRespawning) return RespawnRefusal.Busy;
            if (cost > 0 && pool < cost) return RespawnRefusal.CannotAfford;
            return RespawnRefusal.None;
        }

        public static string Describe(RespawnRefusal r, int cost)
        {
            switch (r)
            {
                case RespawnRefusal.None: return "ok";
                case RespawnRefusal.Disabled: return "the host has turned computer respawns off";
                case RespawnRefusal.RequesterDead: return "you are dead";
                case RespawnRefusal.NotAtComputer: return "you are not at the computer";
                case RespawnRefusal.NotABreakroom: return "this computer is not in a break room";
                case RespawnRefusal.TargetAlive: return "that player is alive";
                case RespawnRefusal.TargetUnknown: return "that player is not in the game";
                case RespawnRefusal.TargetIsRequester: return "you cannot respawn yourself";
                case RespawnRefusal.CannotAfford: return $"not enough roaches (costs {cost})";
                case RespawnRefusal.GameOver: return "the run is over";
                case RespawnRefusal.Busy: return "that player is already respawning";
            }
            return r.ToString();
        }

        // ------------------------------------------------------------ host-run perk effects

        /// <summary>The team's perk set: the union of every player's perk ids (case-sensitive ids, empty ones dropped).</summary>
        public static SortedSet<string> TeamPerks(IEnumerable<IEnumerable<string>> perPlayer)
        {
            var set = new SortedSet<string>(StringComparer.Ordinal);
            if (perPlayer == null) return set;
            foreach (var ids in perPlayer)
                if (ids != null) foreach (var id in ids) if (!string.IsNullOrEmpty(id)) set.Add(id);
            return set;
        }

        /// <summary>
        /// Rule for perk-dependent spawn chances (SSM_PerkChecker) and perk flags: ANY player owning the perk turns the
        /// effect on, once (the vanilla checks ignore stacks, so more owners do not stack).
        /// </summary>
        public static float SpawnCheck(ICollection<string> team, string perkId, float trueValue, float falseValue)
            => !string.IsNullOrEmpty(perkId) && team != null && team.Contains(perkId) ? trueValue : falseValue;

        /// <summary>Rule for the mass buffs (massSpeedMult, massSlow, massResist): the strongest living player's value.</summary>
        public static float Strongest(IEnumerable<float> livingValues)
        {
            float best = 0f;
            if (livingValues == null) return 0f;
            foreach (float v in livingValues) if (v > best) best = v;
            return best;
        }

        /// <summary>Flags to switch: the flags the team's perks need now versus the ones this host set before.</summary>
        public static void FlagChanges(ICollection<string> wanted, ICollection<string> managed, out List<string> set, out List<string> clear)
        {
            set = new List<string>(); clear = new List<string>();
            if (wanted != null) foreach (var f in wanted) if (!string.IsNullOrEmpty(f)) set.Add(f);
            if (managed != null) foreach (var f in managed) if (wanted == null || !wanted.Contains(f)) clear.Add(f);
        }
    }
}
