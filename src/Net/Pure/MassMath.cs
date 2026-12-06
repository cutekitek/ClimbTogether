using System.Collections.Generic;

namespace ClimbTogether.Networking
{
    public static class MassMath
    {
        public static float TeamBest(float runBest, float ownBest, float teamTravel)
        {
            float v = Valid(runBest) ? runBest : 0f;
            if (Valid(ownBest) && ownBest > v) v = ownBest;
            if (Valid(teamTravel) && teamTravel > v) v = teamTravel;
            return v;
        }

        public const ushort AwayLevelMin = AreaRules.ChamberMin;

        public static bool IsAwayLevel(ushort level) => level >= AwayLevelMin;

        private static bool Valid(float f) => !float.IsNaN(f) && !float.IsInfinity(f) && f >= 0f;

        public sealed class DeathWatch
        {
            private readonly HashSet<byte> _alive = new HashSet<byte>();
            private readonly HashSet<byte> _seen = new HashSet<byte>();
            private readonly List<byte> _died = new List<byte>();

            public IReadOnlyList<byte> Update(IEnumerable<KeyValuePair<byte, bool>> players)
            {
                _died.Clear();
                _seen.Clear();
                foreach (var kv in players)
                {
                    _seen.Add(kv.Key);
                    if (kv.Value) _alive.Add(kv.Key);
                    else if (_alive.Remove(kv.Key)) _died.Add(kv.Key);
                }
                int before = _died.Count;
                foreach (var p in _alive) if (!_seen.Contains(p)) _died.Add(p);
                for (int i = before; i < _died.Count; i++) _alive.Remove(_died[i]);
                return _died;
            }

            public void Reset() { _alive.Clear(); _seen.Clear(); _died.Clear(); }
        }
    }
}
