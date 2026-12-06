using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    public static class EntitySpawns
    {
        public static int StaticRegistered, DynamicAnnounced, DynamicCreated, FactoryFailed;
        private static readonly Dictionary<string, GameObject> _prefabsByName = new Dictionary<string, GameObject>();
        private static float _nextPrefabScan;

        internal static void OnLevelIndexed(ushort level, Transform root)
        {
            if (root == null) return;
            foreach (var ge in root.GetComponentsInChildren<GameEntity>(true)) RegisterStatic(ge);
            foreach (var w in root.GetComponentsInChildren<DEN_Deathwall>(true))
            {
                if (!StaticIds.TryGet(w.transform, out var id)) continue;
                var n = DeathwallNet.Attach(w);
                if (!n.IsRegistered) Replicator.Register(n, id, NetConst.HostPeer);
            }
        }

        private static void RegisterStatic(GameEntity ge)
        {
            if (ge == null || !EntityFamilies.IsReplicated(EntityFamilies.Of(ge))) return;
            if (!StaticIds.TryGet(ge.transform, out var id)) return;
            var net = EntityNet.AttachFor(ge);
            if (net == null || net.IsRegistered) return;
            Replicator.Register(net, id, NetConst.HostPeer);
            StaticRegistered++;
            if (EntityKills.PendingLedger.Remove(id.Value) || (!Net.IsHost && EntityKills.StaticKillLedger.Contains(id.Value)))
            {
                EntityKills.StaticKillLedger.Add(id.Value);
                if (!ge.dead) EntityKills.ApplyRemoteKill(net, "", NetConst.InvalidPeer);
            }
        }

        internal static void RegisterExistingStatics()
        {
            foreach (var kv in LevelSpace.Levels)
                if (kv.Value != null && StaticIds.IsIndexed(kv.Key)) OnLevelIndexed(kv.Key, kv.Value);
        }

        internal static void OnLevelForgotten(ushort level)
        {
            if (!LevelSpace.TryGetLevel(level, out var root)) return;
            foreach (var n in root.GetComponentsInChildren<EntityNet>(true)) n.LevelDying = true;
        }

        internal static bool Route(GameObject go)
        {
            var ge = go != null ? go.GetComponent<GameEntity>() : null;
            if (ge == null || ge is ENT_Player) return false;
            if (!EntityFamilies.IsReplicated(EntityFamilies.Of(ge))) return false;
            var net = EntityNet.AttachFor(ge);
            if (net == null) return false;
            if (net.IsRegistered) return true;
            string pid = ge.entityPrefabID ?? "";
            string pname = ProjectileSync.PrefabName(go);
            string data = "";
            try { data = ge.GetEntitySaveData()?.entityData ?? ""; } catch { }
            NetSpawner.Announce(SpawnKinds.Entity, go, net, w =>
            {
                w.WriteString(pid, 96);
                w.WriteString(pname, 128);
                w.WriteString(data.Length > 2000 ? "" : data, 2048);
            });
            DynamicAnnounced++;
            return true;
        }

        internal static GameObject Factory(in SpawnInfo info, BitReader extra)
        {
            string pid = extra.ReadString(96);
            string pname = extra.ReadString(128);
            string data = extra.ReadString(2048);
            if (extra.Overflow) { FactoryFailed++; return null; }
            var prefab = ResolvePrefab(pid, pname);
            if (prefab == null) { FactoryFailed++; CtLog.Warn($"[Entities] cannot spawn entity '{pid}'/'{pname}': prefab not found"); return null; }
            if (!LevelSpace.TryToWorld(info.Level, info.LocalPosition, out var pos)) { FactoryFailed++; return null; }
            var rot = LevelSpace.RotToWorld(info.Level, info.Rotation);
            Transform parent = info.Level != LevelSpace.NoLevel && LevelSpace.TryGetLevel(info.Level, out var lt) ? lt : null;
            var go = UnityEngine.Object.Instantiate(prefab, pos, rot, parent);
            go.name = pname;
            var ge = go.GetComponent<GameEntity>();
            if (ge == null) { UnityEngine.Object.Destroy(go); FactoryFailed++; return null; }
            if (!string.IsNullOrEmpty(data))
            {
                try { ge.LoadEntitySaveData(new GameEntity.BaseEntitySaveData { entityID = pid, entityData = data }); }
                catch (Exception e) { CtLog.Debug("[Entities] entity save data: " + e.Message); }
            }
            if (EntityNet.AttachFor(ge) == null) CtLog.Debug($"[Entities] spawned {pname} is not a replicated family");
            DynamicCreated++;
            return go;
        }

        private static GameObject ResolvePrefab(string pid, string pname)
        {
            if (!string.IsNullOrEmpty(pname) && _prefabsByName.TryGetValue(pname, out var cached) && cached != null) return cached;
            if (!string.IsNullOrEmpty(pid) && pid != "entity")
            {
                try
                {
                    var a = CL_AssetManager.GetAssetGameObject(pid);
                    if (a != null && (string.IsNullOrEmpty(pname) || a.name == pname)) return a;
                }
                catch { }
            }
            if (string.IsNullOrEmpty(pname)) return null;
            if (Time.realtimeSinceStartup >= _nextPrefabScan)
            {
                _nextPrefabScan = Time.realtimeSinceStartup + 3f;
                foreach (var e in Resources.FindObjectsOfTypeAll<GameEntity>())
                {
                    if (e == null || e.gameObject.scene.IsValid() || e.transform.parent != null) continue;
                    _prefabsByName[e.gameObject.name] = e.gameObject;
                }
            }
            if (_prefabsByName.TryGetValue(pname, out var p) && p != null) return p;
            if (!string.IsNullOrEmpty(pid) && pid != "entity") { try { return CL_AssetManager.GetAssetGameObject(pid); } catch { } }
            return null;
        }
    }
}
