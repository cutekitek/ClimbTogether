using System;
using System.Collections.Generic;

namespace ClimbTogether.Networking
{
    public static class EconomyMath
    {
        public const float MinFactor = 0.1f, MaxFactor = 10f;

        public static float Multiplier(int players, bool scaleByPlayers, float factor)
        {
            if (float.IsNaN(factor) || float.IsInfinity(factor)) factor = 1f;
            factor = Math.Max(MinFactor, Math.Min(MaxFactor, factor));
            int n = scaleByPlayers ? Math.Max(1, Math.Min(NetConst.MaxPlayers, players)) : 1;
            return n * factor;
        }

        public static int ApplyIncome(int amount, float multiplier)
        {
            if (amount <= 0 || multiplier == 1f) return amount;
            double v = Math.Round(amount * (double)multiplier, MidpointRounding.AwayFromZero);
            if (v > int.MaxValue / 2) v = int.MaxValue / 2;
            return Math.Max(1, (int)v);
        }

        public static int BankShare(int run, float multiplier)
        {
            if (run <= 0) return run;
            if (multiplier <= 1f) return run;
            return (int)Math.Ceiling(run / (double)multiplier - 1e-9);
        }

        public enum RespawnRefusal { None, Disabled, RequesterDead, NotAtComputer, NotABreakroom, TargetAlive, TargetUnknown, TargetIsRequester, CannotAfford, GameOver, Busy }

        public static RespawnRefusal CheckRespawn(bool enabled, bool requesterAlive, float requesterDistance, float maxDistance,
                                                  bool computerInBreakroom, bool targetKnown, bool targetDead, bool targetIsRequester,
                                                  int pool, int cost, bool gameOver, bool targetAlreadyRespawning)
        {
            if (!enabled) return RespawnRefusal.Disabled;
            if (gameOver) return RespawnRefusal.GameOver;
            if (targetIsRequester) return RespawnRefusal.TargetIsRequester;
            if (!requesterAlive) return RespawnRefusal.RequesterDead;
            if (!(requesterDistance <= maxDistance)) return RespawnRefusal.NotAtComputer;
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


        public static SortedSet<string> TeamPerks(IEnumerable<IEnumerable<string>> perPlayer)
        {
            var set = new SortedSet<string>(StringComparer.Ordinal);
            if (perPlayer == null) return set;
            foreach (var ids in perPlayer)
                if (ids != null) foreach (var id in ids) if (!string.IsNullOrEmpty(id)) set.Add(id);
            return set;
        }

        public static float SpawnCheck(ICollection<string> team, string perkId, float trueValue, float falseValue)
            => !string.IsNullOrEmpty(perkId) && team != null && team.Contains(perkId) ? trueValue : falseValue;

        public static float Strongest(IEnumerable<float> livingValues)
        {
            float best = 0f;
            if (livingValues == null) return 0f;
            foreach (float v in livingValues) if (v > best) best = v;
            return best;
        }

        public static void FlagChanges(ICollection<string> wanted, ICollection<string> managed, out List<string> set, out List<string> clear)
        {
            set = new List<string>(); clear = new List<string>();
            if (wanted != null) foreach (var f in wanted) if (!string.IsNullOrEmpty(f)) set.Add(f);
            if (managed != null) foreach (var f in managed) if (wanted == null || !wanted.Contains(f)) clear.Add(f);
        }
    }
}
