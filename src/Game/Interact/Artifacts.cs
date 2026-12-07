using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using ClimbTogether.Game.Entities;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ClimbTogether.Game.Interact
{
    public static class Artifacts
    {
        public static int RemoteHoldsPlaced, RemoteHoldsReceived, CraftPulls, CraftedEntitiesAnnounced, CraftedEntitiesRequested;

        public static void Init()
        {
            NetSpawner.RegisterKind(SpawnKinds.ArtifactHold, RemoteHoldFactory);
        }

        public static void Reset()
        {
            foreach (var kv in _pulled)
                foreach (var nb in kv.Value) if (nb != null) nb.OnLocalRelease();
            _pulled.Clear();
            _craftedHere.Clear();
        }

        public static string Describe() =>
            $"artifacts remote holds placed {RemoteHoldsPlaced} received {RemoteHoldsReceived} | crafter pulls {CraftPulls} crafted denizens announced {CraftedEntitiesAnnounced} requested {CraftedEntitiesRequested}";


        [ThreadStatic] private static GameObject _spawnerMade;

        internal static void BeforeSpawnerStop() => _spawnerMade = null;

        internal static T SpawnerInstantiate<T>(T original, Vector3 position, Quaternion rotation) where T : Object
        {
            var made = Object.Instantiate(original, position, rotation);
            _spawnerMade = made as GameObject;
            return made;
        }

        private static readonly MethodInfo SpawnerInst = AccessTools.Method(typeof(Artifacts), nameof(SpawnerInstantiate));

        internal static IEnumerable<CodeInstruction> TranspileSpawnerStop(IEnumerable<CodeInstruction> instructions)
        {
            int n = 0;
            foreach (var ci in instructions)
            {
                if (ci.opcode == OpCodes.Call && ci.operand is MethodInfo m && m.DeclaringType == typeof(Object) && m.Name == "Instantiate" && m.IsGenericMethod)
                {
                    var ps = m.GetParameters();
                    if (ps.Length == 3 && ps[1].ParameterType == typeof(Vector3) && ps[2].ParameterType == typeof(Quaternion))
                    {
                        ci.operand = SpawnerInst.MakeGenericMethod(m.GetGenericArguments());
                        n++;
                    }
                }
                yield return ci;
            }
            if (n == 0) CtLog.Warn("[Artifacts] HandItem_Spawner.StopUse: no Instantiate found; remote handholds are not synchronised");
        }

        internal static void AfterSpawnerStop(HandItem_Spawner s)
        {
            var go = _spawnerMade;
            _spawnerMade = null;
            if (!Net.Active || Net.Suppressed || go == null) return;
            if (go.GetComponent<NetObject>() != null) return;
            int index = IndexOfAsset(s.spawnAssets, go.name);
            if (index < 0) { CtLog.Warn($"[Artifacts] remote spawned {go.name}: not one of its spawn assets, not synchronised"); return; }
            string prefab = s.item != null ? s.item.prefabName : "";
            var anchor = AnchorHold(go);
            RemoteHoldsPlaced++;
            var id = NetSpawner.Announce(SpawnKinds.ArtifactHold, go, anchor, w => { w.WriteString(prefab, 128); w.WriteVarUInt((uint)index); }, NetConst.HostPeer);
            CtLog.Info($"[Artifacts] remote marker {go.name} placed at {go.transform.position} → {id}");
        }

        private static int IndexOfAsset(List<GameObject> assets, string instanceName)
        {
            if (assets == null) return -1;
            string n = PrefabName.Of(instanceName);
            for (int i = 0; i < assets.Count; i++)
                if (assets[i] != null && assets[i].name == n) return i;
            return -1;
        }

        private static GameObject RemoteHoldFactory(in SpawnInfo info, BitReader extra)
        {
            string prefab = extra.ReadString(128);
            int index = (int)extra.ReadVarUInt();
            if (extra.Overflow) return null;
            var io = CL_AssetManager.GetItemObjectPrefab(prefab);
            var sp = io != null && io.itemData != null ? io.itemData.handItemAsset as HandItem_Spawner : null;
            if (sp == null || sp.spawnAssets == null || index < 0 || index >= sp.spawnAssets.Count || sp.spawnAssets[index] == null)
            {
                CtLog.Warn($"[Artifacts] no spawn asset #{index} for {prefab}");
                return null;
            }
            if (!LevelSpace.TryToWorld(info.Level, info.LocalPosition, out var pos)) return null;
            var go = Object.Instantiate(sp.spawnAssets[index], pos, LevelSpace.RotToWorld(info.Level, info.Rotation));
            go.transform.parent = InteractScope.LevelParent(info.Level);
            AnchorHold(go);
            RemoteHoldsReceived++;
            return go;
        }

        private const float ClientHoldGrace = 5f;

        private static NetAnchor AnchorHold(GameObject go)
        {
            var anchor = go.AddComponent<NetAnchor>();
            anchor.HostDespawns = true;
            if (!Net.IsHost)
                foreach (var d in go.GetComponents<UT_DestroyAfterTime>()) d.destroyTime += ClientHoldGrace;
            return anchor;
        }


        private static readonly AccessTools.FieldRef<HandItem_Crafter, List<GameEntity>> Picked =
            AccessTools.FieldRefAccess<HandItem_Crafter, List<GameEntity>>("pickedupEntities");

        private static readonly Dictionary<HandItem_Crafter, HashSet<NetBody>> _pulled = new Dictionary<HandItem_Crafter, HashSet<NetBody>>();
        private static readonly HashSet<NetBody> _seen = new HashSet<NetBody>();
        private static readonly List<NetBody> _drop = new List<NetBody>();

        internal static void CrafterTick(HandItem_Crafter c)
        {
            if (!Net.Active || c == null) return;
            if (_pulled.Count > 0) SweepGoneCrafters();
            var list = Picked(c);
            bool any = list != null && list.Count > 0;
            if (!_pulled.TryGetValue(c, out var set))
            {
                if (!any) return;
                set = new HashSet<NetBody>();
                _pulled[c] = set;
            }
            _seen.Clear();
            if (any)
                foreach (var ge in list)
                {
                    if (ge == null) continue;
                    var nb = ge.GetComponent<NetBody>();
                    if (nb == null || !nb.IsRegistered) continue;
                    _seen.Add(nb);
                    if (set.Add(nb)) { nb.OnLocalGrab(); CraftPulls++; }
                }
            _drop.Clear();
            foreach (var nb in set) if (nb == null || !_seen.Contains(nb)) _drop.Add(nb);
            foreach (var nb in _drop) { set.Remove(nb); if (nb != null) nb.OnLocalRelease(); }
            if (set.Count == 0) _pulled.Remove(c);
        }

        private static readonly List<HandItem_Crafter> _goneCrafters = new List<HandItem_Crafter>();

        private static void SweepGoneCrafters()
        {
            _goneCrafters.Clear();
            foreach (var kv in _pulled) if (kv.Key == null) _goneCrafters.Add(kv.Key);
            foreach (var c in _goneCrafters)
            {
                foreach (var nb in _pulled[c]) if (nb != null) nb.OnLocalRelease();
                _pulled.Remove(c);
            }
        }


        private static readonly List<GameObject> _craftedHere = new List<GameObject>();

        public static T CraftInstantiate<T>(T prefab, Vector3 pos, Quaternion rot, Transform parent) where T : Object
        {
            var spawned = Object.Instantiate(prefab, pos, rot, parent);
            try { AfterCraftSpawn(prefab, spawned); }
            catch (Exception e) { CtLog.Error("[Artifacts] crafted spawn", e); }
            return spawned;
        }

        private static GameObject GoOf(Object o) => o is GameObject g ? g : (o as Component)?.gameObject;

        private static void AfterCraftSpawn(Object prefab, Object spawned)
        {
            if (!Net.Active || Net.Suppressed) return;
            var go = GoOf(spawned);
            if (go == null || go.GetComponent<Item_Object>() != null) return;
            var ge = go.GetComponent<GameEntity>();
            if (ge == null || !EntityFamilies.IsReplicated(EntityFamilies.Of(ge))) return;
            if (Net.IsHost)
            {
                SpawnCapture.Queue(go);
                CraftedEntitiesAnnounced++;
                CtLog.Info($"[Artifacts] crafted denizen {go.name}: announced");
                return;
            }
            var pgo = GoOf(prefab);
            string pid = ge.entityPrefabID ?? "";
            string pname = pgo != null ? pgo.name : PrefabName.Of(go.name);
            ushort level = LevelSpace.LevelOf(go.transform);
            Vector3 local;
            if (level != LevelSpace.NoLevel) local = LevelSpace.ToLocal(level, go.transform.position);
            else level = LevelSpace.ToLocal(go.transform.position, out local);
            var rot = LevelSpace.RotToLocal(level, go.transform.rotation);
            NetSpawner.RequestSpawn(SpawnKinds.Entity, level, local, rot, w =>
            {
                w.WriteString(pid, 96);
                w.WriteString(pname, 128);
                w.WriteString("", 2048);
            });
            _craftedHere.Add(go);
            CraftedEntitiesRequested++;
            CtLog.Info($"[Artifacts] crafted denizen {pname}: the host spawns it (level {level})");
        }

        internal static void AfterTryCraft()
        {
            if (_craftedHere.Count == 0) return;
            foreach (var go in _craftedHere)
            {
                if (go == null) continue;
                DG.Tweening.DOTween.Kill(go.transform);
                Object.Destroy(go);
            }
            _craftedHere.Clear();
        }

        private static readonly MethodInfo CraftInst = AccessTools.Method(typeof(Artifacts), nameof(CraftInstantiate));

        internal static IEnumerable<CodeInstruction> TranspileTryCraft(IEnumerable<CodeInstruction> instructions)
        {
            int n = 0;
            foreach (var ci in instructions)
            {
                if (ci.opcode == OpCodes.Call && ci.operand is MethodInfo m && m.DeclaringType == typeof(Object) && m.Name == "Instantiate"
                    && m.IsGenericMethod)
                {
                    var ps = m.GetParameters();
                    if (ps.Length == 4 && ps[1].ParameterType == typeof(Vector3) && ps[2].ParameterType == typeof(Quaternion) && ps[3].ParameterType == typeof(Transform))
                    {
                        ci.operand = CraftInst.MakeGenericMethod(m.GetGenericArguments());
                        n++;
                    }
                }
                yield return ci;
            }
            if (n == 0) CtLog.Warn("[Artifacts] HandItem_Crafter.TryCraft: no Instantiate found; crafted denizens are not synchronised");
        }
    }


    [HarmonyPatch(typeof(HandItem_Spawner), nameof(HandItem_Spawner.StopUse))]
    internal static class Patch_HandItem_Spawner_StopUse
    {
        private static void Prefix() => Artifacts.BeforeSpawnerStop();

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) => Artifacts.TranspileSpawnerStop(instructions);

        private static void Postfix(HandItem_Spawner __instance)
        {
            try { Artifacts.AfterSpawnerStop(__instance); } catch (Exception e) { CtLog.Error("[Artifacts] remote", e); }
        }
    }

    [HarmonyPatch]
    internal static class Patch_HandItem_Crafter
    {
        [HarmonyPatch(typeof(HandItem_Crafter), nameof(HandItem_Crafter.Update))]
        [HarmonyPostfix]
        private static void UpdatePostfix(HandItem_Crafter __instance)
        {
            try { Artifacts.CrafterTick(__instance); } catch (Exception e) { CtLog.Error("[Artifacts] crafter pull", e); }
        }

        [HarmonyPatch(typeof(HandItem_Crafter), nameof(HandItem_Crafter.StopUse))]
        [HarmonyPostfix]
        private static void StopUsePostfix(HandItem_Crafter __instance)
        {
            try { Artifacts.CrafterTick(__instance); } catch (Exception e) { CtLog.Error("[Artifacts] crafter release", e); }
        }

        [HarmonyPatch(typeof(HandItem_Crafter), "TryCraft")]
        [HarmonyTranspiler]
        private static IEnumerable<CodeInstruction> TryCraftTranspiler(IEnumerable<CodeInstruction> instructions)
            => Artifacts.TranspileTryCraft(instructions);

        [HarmonyPatch(typeof(HandItem_Crafter), "TryCraft")]
        [HarmonyFinalizer]
        private static Exception TryCraftFinalizer(Exception __exception)
        {
            try { Artifacts.AfterTryCraft(); } catch (Exception e) { CtLog.Error("[Artifacts] crafted copies", e); }
            return __exception;
        }
    }
}
