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

        public static void FlagChanges(ICollection<string> wanted, ICollection<string> managed, out List<string> set, out List<string> clear)
        {
            set = new List<string>(); clear = new List<string>();
            if (wanted != null) foreach (var f in wanted) if (!string.IsNullOrEmpty(f)) set.Add(f);
            if (managed != null) foreach (var f in managed) if (wanted == null || !wanted.Contains(f)) clear.Add(f);
        }
    }
}
