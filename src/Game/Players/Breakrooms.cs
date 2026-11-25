using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    /// <summary>
    /// Finds "the next breakroom above a death point" among the levels loaded on this machine.
    ///
    /// Game facts (decompiled):
    /// - <c>M_Level.safeArea</c> (public bool, set on the level prefab) marks safe rooms / breakrooms. <c>M_Level.OnSpawn</c>
    ///   increments <c>WorldLoader.safeAreaCount</c> for them and stores <c>safeAreaID</c>; <c>SSM_SafeAreaCounter</c> keys
    ///   session events off it. The "Safe area" HUD (<c>CL_GameManager.SetSafe</c>) is toggled by trigger volumes inside
    ///   those rooms (<c>UT_GameStateController.SetSafe</c>) and reset by <c>WorldLoader.LoadUnload</c> on level change.
    /// - <c>M_Level.spawnPosition</c> / <c>GetSpawnPosition()</c> is the level's player spawn point (fallback: level origin + 5 m).
    /// - Checkpoint save states store <c>M_Level.SaveData.playerRespawnLevel/playerRespawnPositionRelativeToLevel</c>, but
    ///   those are snapshots of where the player stood when saving, not a property of the room, so they are not used.
    /// - LevelSpace ids are host-assigned in generation order (WorldLoader idCounter), so a higher id is further up
    ///   the climb.
    /// </summary>
    internal static class Breakrooms
    {
        /// <summary>Minimum clearance above the death mass for a respawn spot.</summary>
        public const float MassClearance = 3f;

        public static bool TryFindAbove(ushort deathLevel, Vector3 deathLocal, out ushort level, out Vector3 localPos, out float yaw)
        {
            level = LevelSpace.NoLevel; localPos = Vector3.zero; yaw = 0f;
            bool haveDeathY = LevelSpace.TryToWorld(deathLevel, deathLocal, out var deathWorld);
            float massY = SafeMassHeight();
            int bestId = int.MaxValue;
            Transform bestSpawn = null; Vector3 bestPos = Vector3.zero;

            foreach (var kv in LevelSpace.Levels)
            {
                var root = kv.Value;
                if (root == null) continue;
                var lvl = root.GetComponent<M_Level>();
                if (lvl == null || !lvl.safeArea) continue;
                Vector3 spawn = SpawnPoint(lvl, out var spawnT);
                if (deathLevel != LevelSpace.NoLevel)
                {
                    if (kv.Key <= deathLevel) continue;
                }
                else if (haveDeathY && spawn.y <= deathWorld.y + 1f) continue;
                if (spawn.y < massY + MassClearance) continue;
                if (kv.Key < bestId) { bestId = kv.Key; bestPos = spawn; bestSpawn = spawnT; }
            }
            if (bestId == int.MaxValue) return false;
            level = (ushort)bestId;
            localPos = LevelSpace.ToLocal(level, bestPos);
            yaw = bestSpawn != null ? bestSpawn.eulerAngles.y : 0f;
            return true;
        }

        public static Vector3 SpawnPoint(M_Level lvl, out Transform t)
        {
            t = null;
            if (lvl.spawnPosition != null) { t = lvl.spawnPosition; return t.position; }
            var entrance = lvl.levelEntrance;
            if (entrance != null) { t = entrance; return entrance.position + Vector3.up * 1f; }
            return lvl.GetSpawnPosition();
        }

        private static float SafeMassHeight()
        {
            try { return DEN_DeathFloor.GetHeight(); } catch { return -100000f; }
        }

        /// <summary>Debug: id of the next loaded breakroom above the local player (or -1).</summary>
        public static int NextAboveLocal()
        {
            var p = ENT_Player.playerObject;
            if (p == null) return -1;
            ushort lvl = LevelSpace.ToLocal(p.transform.position, out var local);
            return TryFindAbove(lvl, local, out var id, out _, out _) ? id : -1;
        }
    }
}
