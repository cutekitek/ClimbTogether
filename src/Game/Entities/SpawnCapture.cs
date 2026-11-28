using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ClimbTogether.Game.Entities
{
    /// <summary>
    /// Instantiate wrappers swapped into spawner methods by <see cref="Transpile"/>.
    /// <list type="bullet">
    /// <item>Host: instantiate, then queue the object for <c>SpawnRouting.Announce</c> (flushed at the end of the frame
    /// so the spawner's own setup — parenting, data, forces — is applied first).</item>
    /// <item>Client: if the prefab is replicated by some module (denizen, prop, item) return null (the host's copy
    /// arrives through NetSpawner); decoration and local scares are instantiated normally. Only used at call sites
    /// whose result is discarded or null-safe; other spawners are skipped on clients by a prefix.</item>
    /// </list>
    /// Seeded rng consumption is unchanged (the prefab argument is still evaluated), so later local spawns of the
    /// same spawner stay deterministic.
    /// </summary>
    public static class SpawnCapture
    {
        private static readonly List<GameObject> _queue = new List<GameObject>();
        public static int Announced, Skipped, Unrouted;

        public static void Queue(GameObject go)
        {
            if (go != null && Net.IsHost && !_queue.Contains(go)) _queue.Add(go);
            Game.Interact.WorldFxSpawns.NoteQueued(go);   // spawned inside a host-only spawner (presentation replay)
        }

        /// <summary>Called from the module every Update/LateUpdate.</summary>
        internal static void Flush()
        {
            if (_queue.Count == 0) return;
            var batch = _queue.ToArray();
            _queue.Clear();
            foreach (var go in batch)
            {
                if (go == null) continue;
                try { if (SpawnRouting.Announce(go)) Announced++; else Unrouted++; }
                catch (Exception e) { CtLog.Error("[Entities] SpawnRouting.Announce " + go.name, e); }
            }
        }

        internal static void Clear() => _queue.Clear();

        private static GameObject GoOf(Object o) => o is GameObject g ? g : (o as Component)?.gameObject;

        private static bool ClientSkip(Object prefab)
        {
            if (!Net.IsClient) return false;
            if (EntityFamilies.IsReplicatedPrefab(GoOf(prefab))) { Skipped++; return true; }
            return false;
        }

        private static T After<T>(T spawned) where T : Object
        {
            if (Net.IsHost && spawned != null) Queue(GoOf(spawned));
            return spawned;
        }

        public static T Inst3<T>(T prefab, Vector3 pos, Quaternion rot) where T : Object
            => ClientSkip(prefab) ? null : After(Object.Instantiate(prefab, pos, rot));

        public static T Inst4<T>(T prefab, Vector3 pos, Quaternion rot, Transform parent) where T : Object
            => ClientSkip(prefab) ? null : After(Object.Instantiate(prefab, pos, rot, parent));

        public static T Inst1<T>(T prefab) where T : Object
            => ClientSkip(prefab) ? null : After(Object.Instantiate(prefab));

        public static T Inst2<T>(T prefab, Transform parent) where T : Object
            => ClientSkip(prefab) ? null : After(Object.Instantiate(prefab, parent));

        private static readonly MethodInfo M1 = AccessTools.Method(typeof(SpawnCapture), nameof(Inst1));
        private static readonly MethodInfo M2 = AccessTools.Method(typeof(SpawnCapture), nameof(Inst2));
        private static readonly MethodInfo M3 = AccessTools.Method(typeof(SpawnCapture), nameof(Inst3));
        private static readonly MethodInfo M4 = AccessTools.Method(typeof(SpawnCapture), nameof(Inst4));

        /// <summary>
        /// Replaces every generic <c>Object.Instantiate&lt;T&gt;</c> call with the matching wrapper. Logs (and leaves the
        /// method vanilla) when no call was found, so a game update that changes the spawner fails safe.
        /// </summary>
        public static IEnumerable<CodeInstruction> Transpile(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            var list = instructions.ToList();
            int n = 0;
            foreach (var ci in list)
            {
                if (ci.opcode != OpCodes.Call || !(ci.operand is MethodInfo m) || m.DeclaringType != typeof(Object) || m.Name != "Instantiate" || !m.IsGenericMethod)
                    continue;
                var ps = m.GetParameters();
                MethodInfo w = null;
                if (ps.Length == 1) w = M1;
                else if (ps.Length == 2 && ps[1].ParameterType == typeof(Transform)) w = M2;
                else if (ps.Length == 3 && ps[1].ParameterType == typeof(Vector3) && ps[2].ParameterType == typeof(Quaternion)) w = M3;
                else if (ps.Length == 4 && ps[1].ParameterType == typeof(Vector3) && ps[3].ParameterType == typeof(Transform)) w = M4;
                if (w == null) continue;
                ci.operand = w.MakeGenericMethod(m.GetGenericArguments());
                n++;
            }
            if (n == 0) CtLog.Warn($"[Entities] SpawnCapture: no Instantiate found in {original?.DeclaringType?.Name}.{original?.Name}; spawns there are not replicated");
            else CtLog.Debug($"[Entities] SpawnCapture: {n} Instantiate call(s) in {original?.DeclaringType?.Name}.{original?.Name}");
            return list;
        }
    }

    // ------------------------------------------------------------------------ spawner patches

    /// <summary>Spawners whose Instantiate result is discarded: run on every peer, gated per prefab.</summary>
    [HarmonyPatch]
    internal static class GatedSpawnersPatch
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(UT_RadiusSpawner), nameof(UT_RadiusSpawner.Spawn));
            yield return AccessTools.Method(typeof(UT_TriggerSpawner), nameof(UT_TriggerSpawner.Spawn));
            yield return AccessTools.Method(typeof(UT_MeshFaceSpawner), nameof(UT_MeshFaceSpawner.Spawn));
            foreach (var m in AccessTools.GetDeclaredMethods(typeof(UT_ObjectSpawner)))
                if (m.Name.StartsWith("Spawn")) yield return m;
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
            => SpawnCapture.Transpile(instructions, __originalMethod);

        internal static System.Type FindNested(System.Type t, System.Func<System.Type, bool> match)
        {
            foreach (var n in t.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (match(n)) return n;
                var deeper = FindNested(n, match);
                if (deeper != null) return deeper;
            }
            return null;
        }
    }

    /// <summary>UT_SPT_Spawner (loot/denizen tables, uses unseeded jitter): host only, spawns announced.</summary>
    [HarmonyPatch(typeof(UT_SPT_Spawner), nameof(UT_SPT_Spawner.Spawn), new[] { typeof(string) })]
    internal static class SptSpawnerPatch
    {
        private static bool Prefix() => !Net.IsClient;

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
            => SpawnCapture.Transpile(instructions, __originalMethod);
    }

    /// <summary>UT_SpawnEntity.SpawnCustom: clients skip replicated prefabs (rng still consumed), host announces.</summary>
    [HarmonyPatch(typeof(UT_SpawnEntity), nameof(UT_SpawnEntity.SpawnCustom))]
    internal static class SpawnEntityPatch
    {
        private static readonly AccessTools.FieldRef<UT_SpawnEntity, PcgRandom> Rng = AccessTools.FieldRefAccess<UT_SpawnEntity, PcgRandom>("rng");

        private static bool Prefix(UT_SpawnEntity __instance, GameObject __0)
        {
            if (!Net.IsClient || !EntityFamilies.IsReplicatedPrefab(__0)) return true;
            ref var rng = ref Rng(__instance);
            rng.InsideUnitSphere(); rng.InsideUnitSphere(); // keep the seeded sequence aligned with the host
            SpawnCapture.Skipped++;
            return false;
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
            => SpawnCapture.Transpile(instructions, __originalMethod);
    }

    /// <summary>UT_SpawnEntityByID.SpawnCustom: clients skip replicated assets.</summary>
    [HarmonyPatch(typeof(UT_SpawnEntityByID), nameof(UT_SpawnEntityByID.SpawnCustom))]
    internal static class SpawnEntityByIdPatch
    {
        private static bool Prefix(UT_SpawnEntityByID __instance, string __0)
        {
            if (!Net.IsClient) return true;
            GameObject asset = null;
            try { asset = CL_AssetManager.GetAssetGameObject(__0, __instance.customDatabase); } catch { }
            if (asset != null && !EntityFamilies.IsReplicatedPrefab(asset)) return true;
            SpawnCapture.Skipped++;
            return false;
        }
    }

    /// <summary>
    /// UT_SpawnEntityByID instantiates inside a compiler-generated coroutine (local function WaitToSpawn): resolved
    /// dynamically; if the shape changed the patch fails alone (host spawns there are then not replicated).
    /// </summary>
    [HarmonyPatch]
    internal static class SpawnEntityByIdCoroutinePatch
    {
        private static MethodBase TargetMethod()
        {
            // The iterator is a local function of SpawnCustom, nested two levels deep:
            // UT_SpawnEntityByID.<>c__DisplayClassN_0.<<SpawnCustom>g__WaitToSpawn|0>d
            var inner = GatedSpawnersPatch.FindNested(typeof(UT_SpawnEntityByID), t => t.Name.Contains("WaitToSpawn"));
            return inner != null ? AccessTools.Method(inner, "MoveNext") : null;
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
            => SpawnCapture.Transpile(instructions, __originalMethod);
    }

    /// <summary>
    /// ENV_DenizenWaveZone: host only. "Player in zone" / "distance from player" consider every living player; the
    /// huntPlayer steering target is redirected by <see cref="AIPlayerRedirectPatch"/> (nearest player to the zone).
    /// </summary>
    [HarmonyPatch]
    internal static class WaveZonePatches
    {
        [HarmonyPatch(typeof(ENV_DenizenWaveZone), "Update")]
        [HarmonyPrefix]
        private static bool UpdatePrefix() => !Net.IsClient;

        [HarmonyPatch(typeof(ENV_DenizenWaveZone), nameof(ENV_DenizenWaveZone.IsPlayerInWaveZone))]
        [HarmonyPrefix]
        private static bool InZonePrefix(ENV_DenizenWaveZone __instance, ref bool __result)
        {
            if (!Net.Active) return true;
            var all = PlayerRegistry.All;
            bool any = false;
            for (int i = 0; i < all.Count && !any; i++)
                if (all[i].Alive) any = __instance.waveZoneBounds.Contains(__instance.transform.InverseTransformPoint(all[i].Position));
            __result = any;
            return false;
        }

        [HarmonyPatch(typeof(ENV_DenizenWaveZone), nameof(ENV_DenizenWaveZone.GetManhattenDistanceFromPlayer))]
        [HarmonyPrefix]
        private static bool DistancePrefix(Vector3 __0, ref float __result)
        {
            if (!Net.Active) return true;
            float best = float.PositiveInfinity;
            var all = PlayerRegistry.All;
            for (int i = 0; i < all.Count; i++)
            {
                if (!all[i].Alive) continue;
                var d = __0 - all[i].Position;
                best = Mathf.Min(best, Mathf.Abs(d.x) + Mathf.Abs(d.y) + Mathf.Abs(d.z));
            }
            if (float.IsPositiveInfinity(best)) return true;
            __result = best;
            return false;
        }

        [HarmonyPatch(typeof(ENV_DenizenWaveZone), "SpawnDenizens")]
        [HarmonyTranspiler]
        private static IEnumerable<CodeInstruction> SpawnTranspiler(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
            => SpawnCapture.Transpile(instructions, __originalMethod);
    }

    /// <summary>ENV_TickEggSack: proximity check and tick spawning run on the host only (ticks announced).</summary>
    [HarmonyPatch]
    internal static class TickEggSackPatches
    {
        [HarmonyPatch(typeof(ENV_TickEggSack), "Update")]
        [HarmonyPrefix]
        private static bool UpdatePrefix() => !Net.IsClient;

        [HarmonyPatch(typeof(ENV_TickEggSack), nameof(ENV_TickEggSack.SpawnTicks))]
        [HarmonyPrefix]
        private static bool SpawnPrefix() => !Net.IsClient;

        [HarmonyPatch(typeof(ENV_TickEggSack), nameof(ENV_TickEggSack.SpawnTicks))]
        [HarmonyTranspiler]
        private static IEnumerable<CodeInstruction> SpawnTranspiler(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
            => SpawnCapture.Transpile(instructions, __originalMethod);

        /// <summary>Host: "a player is near" = any living player.</summary>
        [HarmonyPatch(typeof(ENV_TickEggSack), nameof(ENV_TickEggSack.CheckForPlayer))]
        [HarmonyPrefix]
        private static bool CheckPrefix(ENV_TickEggSack __instance, ref bool __result)
        {
            if (!Net.Active) return true;
            if (CL_GameManager.HasActiveFlag("pacifyroaches")) { __result = false; return false; }
            var all = PlayerRegistry.All;
            bool near = false;
            for (int i = 0; i < all.Count && !near; i++)
                near = all[i].Alive && Vector3.Distance(all[i].Position, __instance.transform.position) <= __instance.playerProximitySpawnRadius;
            __result = near;
            return false;
        }
    }

    /// <summary>CL_GameManager.PlayerDistance → distance to the nearest living player (session only).</summary>
    [HarmonyPatch(typeof(CL_GameManager), nameof(CL_GameManager.PlayerDistance))]
    internal static class PlayerDistancePatch
    {
        private static bool Prefix(Vector3 __0, ref float __result)
        {
            if (!Net.Active) return true;
            float best = float.PositiveInfinity;
            var all = PlayerRegistry.All;
            for (int i = 0; i < all.Count; i++)
                if (all[i].Alive) best = Mathf.Min(best, Vector3.Distance(all[i].Position, __0));
            if (float.IsPositiveInfinity(best)) return true; // nobody alive / registry empty: vanilla
            __result = best;
            return false;
        }
    }
}
