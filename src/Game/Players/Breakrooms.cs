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

        /// <summary>
        /// Co-op respawn rule: a dead player comes back when a LIVING teammate reaches a breakroom above the death
        /// point; the respawn happens in that breakroom (so the team is together). Returns false until that happens.
        /// </summary>
        public static bool TryReachedByTeam(ushort deathLevel, Vector3 deathLocal, byte deadPeer, out ushort level, out Vector3 localPos, out float yaw)
        {
            level = LevelSpace.NoLevel; localPos = Vector3.zero; yaw = 0f;
            float massY = SafeMassHeight();
            bool haveDeathY = LevelSpace.TryToWorld(deathLevel, deathLocal, out var deathWorld);
            int best = int.MaxValue;
            foreach (var p in PlayerRegistry.All)
            {
                if (!p.Alive || p.Peer == deadPeer || p.Level == LevelSpace.NoLevel) continue;
                if (deathLevel != LevelSpace.NoLevel ? p.Level <= deathLevel : (haveDeathY && p.Position.y <= deathWorld.y + 1f)) continue;
                if (!LevelSpace.TryGetLevel(p.Level, out var root)) continue;
                var lvl = root.GetComponent<M_Level>();
                if (lvl == null || !lvl.safeArea || !root.gameObject.activeInHierarchy) continue; // wait until it's streamed in
                if (p.Level < best) best = p.Level; // several teammates in different breakrooms: the lowest one
            }
            if (best == int.MaxValue) return false;
            LevelSpace.TryGetLevel((ushort)best, out var r);
            var m = r.GetComponent<M_Level>();
            var spawn = SpawnPoint(m, out var spawnT);
            if (spawn.y < massY + MassClearance) return false;
            level = (ushort)best;
            localPos = LevelSpace.ToLocal(level, spawn);
            yaw = spawnT != null ? spawnT.eulerAngles.y : 0f;
            return true;
        }

        /// <summary>Layers the player's CharacterController actually collides with (raycasting ~0 found non-solid geometry).</summary>
        private static int PlayerMask()
        {
            var p = ENT_Player.playerObject;
            if (p == null) return ~0;
            int layer = p.gameObject.layer, mask = 0;
            for (int i = 0; i < 32; i++) if (!Physics.GetIgnoreLayerCollision(layer, i)) mask |= 1 << i;
            return mask;
        }

        /// <summary>Players (local body, remote proxies) may overlap the spot; only world geometry blocks it.</summary>
        private static int PlayerLayerBit()
        {
            var p = ENT_Player.playerObject;
            return p != null ? 1 << p.gameObject.layer : 0;
        }

        private static System.Collections.Generic.IEnumerable<Component> MachinesIn(M_Level lvl)
        {
            foreach (var c in lvl.GetComponentsInChildren<ENV_VendingMachine>(true)) yield return c;
            foreach (var c in lvl.GetComponentsInChildren<ENV_Recycler>(true)) yield return c;
            foreach (var c in lvl.GetComponentsInChildren<ENV_RationVendor>(true)) yield return c;
            foreach (var c in lvl.GetComponentsInChildren<ENV_ItemPrinter>(true)) yield return c;
        }

        public static Vector3 SpawnPoint(M_Level lvl, out Transform t)
        {
            t = null;
            if (lvl.spawnPosition != null) { t = lvl.spawnPosition; return t.position; }

            // Breakrooms (interlude rooms) contain machines; standing in front of one is inside the room and away
            // from the shaft/door volumes (entrance/exit midpoints proved lethal: "silodoor" crush on respawn).
            foreach (var machine in MachinesIn(lvl))
            {
                var mt = machine.transform;
                if (!lvl.gameObject.activeInHierarchy)
                {
                    // colliders are off in an inactive level: no raycasts; stand in front of the machine's pivot (its base)
                    t = mt;
                    return mt.position + mt.forward * 1.6f + Vector3.up * 1.1f;
                }
                foreach (var dir in new[] { mt.forward, mt.forward + mt.right * 0.6f, mt.forward - mt.right * 0.6f })
                {
                    var p = mt.position + dir.normalized * 1.6f + Vector3.up * 1.5f;
                    if (!Physics.Raycast(p, Vector3.down, out var hit, 4f, PlayerMask(), QueryTriggerInteraction.Ignore)) continue;
                    // must be the floor the machine stands on (behind/beside a machine can be outside the room: a hit
                    // 15 m lower killed a respawning player)
                    if (Mathf.Abs(hit.point.y - mt.position.y) > 1.0f) continue;
                    var stand = hit.point + Vector3.up * 1.1f;
                    if (Physics.CheckCapsule(stand + Vector3.up * 0.4f, stand + Vector3.up * 0.9f, 0.35f, PlayerMask() & ~PlayerLayerBit(), QueryTriggerInteraction.Ignore)) continue;
                    t = mt;
                    return stand;
                }
            }

            var entrance = lvl.levelEntrance;
            var exit = lvl.levelExit;
            if (entrance != null && exit != null)
            {
                // Not the entrance itself: breakroom entrances can be door/crusher volumes (seen: "silodoor" kills on
                // respawn). Use a point inside the room, between entrance and exit, dropped onto the floor.
                t = entrance;
                for (float f = 0.4f; f <= 0.8f; f += 0.2f)
                {
                    var p = Vector3.Lerp(entrance.position, exit.position, f) + Vector3.up * 1.5f;
                    if (Physics.Raycast(p, Vector3.down, out var hit, 20f, PlayerMask(), QueryTriggerInteraction.Ignore))
                    {
                        var stand = hit.point + Vector3.up * 1.1f;
                        if (!Physics.CheckCapsule(stand + Vector3.up * 0.4f, stand + Vector3.up * 0.9f, 0.35f, PlayerMask(), QueryTriggerInteraction.Ignore))
                            return stand;
                    }
                }
            }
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
