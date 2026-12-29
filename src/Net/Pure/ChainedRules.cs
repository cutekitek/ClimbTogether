using System.Collections.Generic;

namespace ClimbTogether.Networking
{
    public enum RopeBody : byte { Fixed = 0, Gripping = 1, Standing = 2, Loose = 3 }

    public static class ChainedRules
    {
        public const float MinLength = 3f;
        public const float MaxLength = 20f;
        public const float DefaultLength = 12f;

        public static float Yield(RopeBody body)
        {
            switch (body)
            {
                case RopeBody.Gripping: return 0.1f;
                case RopeBody.Standing: return 0.5f;
                case RopeBody.Loose: return 1f;
                default: return 0f;
            }
        }

        public static float Share(RopeBody mine, RopeBody other)
        {
            float a = Yield(mine), b = Yield(other);
            return a <= 0f ? 0f : a / (a + b);
        }

        public static float WeightShare(float weight, int holders) => holders > 0 && weight > 0f ? weight / holders : 0f;

        public static void Arrange(List<byte> order, IReadOnlyList<byte> known, HashSet<byte> cuts)
        {
            for (int i = order.Count - 1; i >= 0; i--)
            {
                if (Has(known, order[i])) continue;
                if (cuts.Remove(order[i]) && i > 0) cuts.Add(order[i - 1]);
                order.RemoveAt(i);
            }
            if (order.Count > 0) cuts.Remove(order[order.Count - 1]);
            for (int i = 0; i < known.Count; i++)
                if (!order.Contains(known[i])) order.Add(known[i]);
        }

        public static uint CutMask(List<byte> order, IReadOnlyList<byte> present, HashSet<byte> cuts)
        {
            uint mask = 0;
            for (int i = 0; i + 1 < present.Count; i++)
                for (int k = order.IndexOf(present[i]); k >= 0 && k < order.Count && order[k] != present[i + 1]; k++)
                    if (cuts.Contains(order[k])) { mask |= 1u << i; break; }
            return mask;
        }

        public static void Retie(List<byte> order, IReadOnlyList<byte> present, HashSet<byte> cuts, byte peer)
        {
            int at = order.IndexOf(peer);
            if (at < 0) return;
            for (int k = at; k < order.Count && (k == at || !Has(present, order[k])); k++) cuts.Remove(order[k]);
            for (int k = at - 1; k >= 0; k--)
            {
                cuts.Remove(order[k]);
                if (Has(present, order[k])) break;
            }
        }

        public static bool Same(IReadOnlyList<byte> a, IReadOnlyList<byte> b)
        {
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++) if (a[i] != b[i]) return false;
            return true;
        }

        private static bool Has(IReadOnlyList<byte> list, byte peer)
        {
            for (int i = 0; i < list.Count; i++) if (list[i] == peer) return true;
            return false;
        }
    }
}
