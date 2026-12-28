using ClimbTogether.Game.Players;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.World
{
    internal static class ReloadSpot
    {
        private const float SettleSeconds = 1f;
        private const float MaxWaitForOthers = 10f;
        private const float MaxSeconds = 120f;

        private static Vector3 _local;
        private static bool _expected;
        private static float _since, _aliveSince = -1f, _allAliveSince = -1f;

        public static bool Rebuilding { get; private set; }

        internal static void Expect(Vector3 local)
        {
            _local = local;
            _expected = true;
            Rebuilding = false;
        }

        internal static void WorldReset()
        {
            if (!_expected) return;
            _expected = false;
            Rebuilding = true;
            _since = Time.realtimeSinceStartup;
            _aliveSince = _allAliveSince = -1f;
        }

        internal static void End() { _expected = false; Rebuilding = false; }

        internal static bool TryGet(out Vector3 world)
        {
            world = default;
            if (!Rebuilding) return false;
            var wl = WorldLoader.instance;
            var levels = wl != null ? wl.currentBranch?.levelTracker : null;
            var saved = levels != null && levels.Count > 0 ? levels[0]?.GetLevel() : null;
            if (saved == null) return false;
            world = saved.transform.TransformPoint(_local);
            return true;
        }

        internal static void Tick()
        {
            if (!Rebuilding) return;
            float now = Time.realtimeSinceStartup;
            if (now - _since > MaxSeconds) { End(); return; }
            if (Spectator.IsOutOfPlay(ENT_Player.playerObject)) { _aliveSince = _allAliveSince = -1f; return; }
            if (_aliveSince < 0f) _aliveSince = now;
            bool all = true;
            foreach (var p in PlayerRegistry.InRun) if (p != null && !p.IsLocal && !p.Alive) { all = false; break; }
            if (!all) _allAliveSince = -1f;
            else if (_allAliveSince < 0f) _allAliveSince = now;
            if (now - _aliveSince > MaxWaitForOthers || (all && now - _allAliveSince > SettleSeconds)) End();
        }
    }
}
