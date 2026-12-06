using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    internal static class Breakrooms
    {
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
                    if (kv.Key < deathLevel) continue;
                    if (kv.Key == deathLevel && !(haveDeathY && spawn.y > deathWorld.y + SameLevelRise)) continue;
                }
                if (haveDeathY && spawn.y <= deathWorld.y + 1f) continue;
                if (spawn.y < massY + MassClearance) continue;
                if (kv.Key < bestId) { bestId = kv.Key; bestPos = spawn; bestSpawn = spawnT; }
            }
            if (bestId == int.MaxValue) return false;
            level = (ushort)bestId;
            localPos = LevelSpace.ToLocal(level, bestPos);
            yaw = bestSpawn != null ? bestSpawn.eulerAngles.y : 0f;
            return true;
        }

        public const float SameLevelRise = 6f;

        private static int PlayerMask()
        {
            var p = ENT_Player.playerObject;
            if (p == null) return ~0;
            int layer = p.gameObject.layer, mask = 0;
            for (int i = 0; i < 32; i++) if (!Physics.GetIgnoreLayerCollision(layer, i)) mask |= 1 << i;
            return mask;
        }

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

            foreach (var machine in MachinesIn(lvl))
            {
                var mt = machine.transform;
                if (!lvl.gameObject.activeInHierarchy)
                {
                    t = mt;
                    return SpawnPlacement.StandOn(mt.position + mt.forward * 1.6f);
                }
                foreach (var dir in new[] { mt.forward, mt.forward + mt.right * 0.6f, mt.forward - mt.right * 0.6f })
                {
                    var p = mt.position + dir.normalized * 1.6f + Vector3.up * 1.5f;
                    if (!Physics.Raycast(p, Vector3.down, out var hit, 4f, PlayerMask(), QueryTriggerInteraction.Ignore)) continue;
                    if (Mathf.Abs(hit.point.y - mt.position.y) > 1.0f) continue;
                    var stand = SpawnPlacement.StandOn(hit.point);
                    if (SpawnPlacement.Blocked(stand, PlayerMask() & ~PlayerLayerBit())) continue;
                    t = mt;
                    return stand;
                }
            }

            var entrance = lvl.levelEntrance;
            var exit = lvl.levelExit;
            if (entrance != null && exit != null)
            {
                t = entrance;
                for (float f = 0.4f; f <= 0.8f; f += 0.2f)
                {
                    var p = Vector3.Lerp(entrance.position, exit.position, f) + Vector3.up * 1.5f;
                    if (Physics.Raycast(p, Vector3.down, out var hit, 20f, PlayerMask(), QueryTriggerInteraction.Ignore))
                    {
                        var stand = SpawnPlacement.StandOn(hit.point);
                        if (!SpawnPlacement.Blocked(stand, PlayerMask() & ~PlayerLayerBit()))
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

        public static int NextAboveLocal()
        {
            var p = ENT_Player.playerObject;
            if (p == null) return -1;
            ushort lvl = LevelSpace.ToLocal(p.transform.position, out var local);
            return TryFindAbove(lvl, local, out var id, out _, out _) ? id : -1;
        }
    }
}
