using System.Collections.Generic;

namespace ClimbTogether.Networking
{
    /// <summary>
    /// Unity-free death-mass rules (unit-tested), used by Game/Entities/MassRun.cs.
    /// </summary>
    public static class MassMath
    {
        /// <summary>
        /// The run's team best travel distance (feeds vanilla's Endless speed tiers at 5000 m / 10000 m): it never goes
        /// down during a run; the host's own best and the furthest current travel of any player can raise it. Non-finite
        /// or negative inputs are ignored.
        /// </summary>
        public static float TeamBest(float runBest, float ownBest, float teamTravel)
        {
            float v = Valid(runBest) ? runBest : 0f;
            if (Valid(ownBest) && ownBest > v) v = ownBest;
            if (Valid(teamTravel) && teamTravel > v) v = teamTravel;
            return v;
        }

        /// <summary>First level id of the chamber range (bazaar chambers 0xFFC0.., per-player Rho chambers 0xFF80..;
        /// the same bound as AreaRules.ChamberMin on main). Level 0 (NoLevel) is the world.</summary>
        public const ushort AwayLevelMin = AreaRules.ChamberMin; // Rho and bazaar chambers (AreaRules)

        /// <summary>A player whose level id is a chamber is in another area: absent for the mass.</summary>
        public static bool IsAwayLevel(ushort level) => level >= AwayLevelMin;

        private static bool Valid(float f) => !float.IsNaN(f) && !float.IsInfinity(f) && f >= 0f;

        /// <summary>
        /// Remembers who was alive and reports the players who died (or left) since the last update, once each.
        /// A player seen for the first time dead is not reported (nothing of theirs can be stale yet).
        /// </summary>
        public sealed class DeathWatch
        {
            private readonly HashSet<byte> _alive = new HashSet<byte>();
            private readonly HashSet<byte> _seen = new HashSet<byte>();
            private readonly List<byte> _died = new List<byte>();

            /// <summary><paramref name="players"/>: every registered player with its alive flag. Returns the peers that
            /// were alive at the previous update and are dead or gone now (the list is reused).</summary>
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
                foreach (var p in _alive) if (!_seen.Contains(p)) _died.Add(p);   // left the session
                for (int i = before; i < _died.Count; i++) _alive.Remove(_died[i]);
                return _died;
            }

            public void Reset() { _alive.Clear(); _seen.Clear(); _died.Clear(); }
        }
    }
}
