using System;
using System.Collections.Generic;
using System.Reflection;
using ClimbTogether.Game.Interact;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ClimbTogether.Game.Entities
{
    public static class ProjectileHolds
    {
        public static int Placed, Received, ReplicaDropped;

        [ThreadStatic] private static GameObject _made;

        public static void Init() => NetSpawner.RegisterKind(SpawnKinds.ProjectileHold, Factory);

        public static string Describe() => $"projectile holds placed {Placed} received {Received} replica copies dropped {ReplicaDropped}";

        internal static T HitInstantiate<T>(T original, Vector3 position, Quaternion rotation) where T : Object
        {
            var made = Object.Instantiate(original, position, rotation);
            _made = made as GameObject;
            return made;
        }

        private static readonly MethodInfo HitInst = AccessTools.Method(typeof(ProjectileHolds), nameof(HitInstantiate));

        internal static IEnumerable<CodeInstruction> Transpile(IEnumerable<CodeInstruction> instructions)
            => InstantiateCalls.Redirect(instructions, InstantiateCalls.Shape.PosRot, HitInst,
                "[Entities] Projectile.CreateHitEffect: no Instantiate found; projectile handholds are not synchronised");

        internal static void Before() => _made = null;

        internal static void After(Projectile p, RaycastHit hit, Projectile.HitEffect effect)
        {
            var go = _made;
            _made = null;
            if (!Net.Active || Net.Suppressed || go == null || p == null || effect == null) return;
            bool item = SpawnedItems.HasItem(go);
            if ((!item && go.GetComponentInChildren<CL_Handhold>(true) == null) || go.GetComponent<NetObject>() != null) return;
            if (p.GetComponent<ProjectileReplica>() != null)
            {
                ReplicaDropped++;
                Object.Destroy(go);
                return;
            }
            if (item) { StuckItems.OnItemPlaced(go, hit.collider); return; }
            if (p.GetComponent<ProjectileOrigin>() == null) return;
            string prefab = ProjectileSync.PrefabName(p.gameObject);
            string effectName = effect.hitEffect == p.hitEffect ? "" : effect.name ?? "";
            NetId parentId = NetId.None;
            if (hit.collider != null) InteractScope.TryGetId(hit.collider, out parentId);
            var anchor = go.AddComponent<NetAnchor>();
            Placed++;
            var id = NetSpawner.Announce(SpawnKinds.ProjectileHold, go, anchor, w => { w.WriteString(prefab, 128); w.WriteString(effectName, 64); parentId.Write(w); }, Net.LocalPeer);
            CtLog.Info($"[Entities] projectile hold {go.name} from {prefab} placed at {go.transform.position} -> {id}");
        }

        private static GameObject Factory(in SpawnInfo info, BitReader extra)
        {
            string prefab = extra.ReadString(128);
            string effectName = extra.ReadString(64);
            var parentId = NetId.Read(extra);
            if (extra.Overflow) return null;
            var p = ProjectileSync.FindPrefab(prefab);
            GameObject asset = null;
            if (p != null)
            {
                if (effectName.Length == 0) asset = p.hitEffect;
                else if (p.customHitEffects != null)
                    foreach (var e in p.customHitEffects) if (e != null && e.name == effectName) { asset = e.hitEffect; break; }
            }
            if (asset == null) { CtLog.Warn($"[Entities] no hit effect '{effectName}' on projectile {prefab}"); return null; }
            if (!LevelSpace.TryToWorld(info.Level, info.LocalPosition, out var pos)) return null;
            GameObject go;
            using (Net.Suppress())
            {
                go = Object.Instantiate(asset, pos, LevelSpace.RotToWorld(info.Level, info.Rotation));
                go.transform.parent = InteractScope.LevelParent(info.Level);
                Transform surface = null;
                if (!parentId.IsNone)
                {
                    if (Replicator.TryGet(parentId, out var pno)) surface = pno.transform;
                    else if (StaticIds.TryResolve(parentId, out var st)) surface = st;
                }
                if (surface != null) go.AddComponent<UT_SoftParent>().Initialize(surface);
            }
            go.AddComponent<NetAnchor>();
            Received++;
            CtLog.Info($"[Entities] projectile hold {go.name} from {prefab} received at {pos}");
            return go;
        }
    }

    [HarmonyPatch(typeof(Projectile), "CreateHitEffect")]
    internal static class Patch_Projectile_CreateHitEffect
    {
        private static void Prefix() => ProjectileHolds.Before();

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) => ProjectileHolds.Transpile(instructions);

        private static void Postfix(Projectile __instance, RaycastHit __0, Projectile.HitEffect __1)
        {
            try { ProjectileHolds.After(__instance, __0, __1); } catch (Exception e) { CtLog.Error("[Entities] projectile hold", e); }
        }
    }
}
