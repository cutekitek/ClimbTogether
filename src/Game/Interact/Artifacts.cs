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
    /// <summary>
    /// Artifacts whose world effect vanilla only creates on the user's machine.
    /// <list type="bullet">
    /// <item><b>Remote</b> (Item_Artifact_Remote, HandItem_Spawner): StopUse instantiates
    /// <c>Item_Artifact_Remote_Handhold</c> (a secure CL_Handhold that destroys itself after 30 s) under the current
    /// level root. It existed for the user only, so nobody else could grab the marker. The new child is announced like
    /// a placed piton (spawn kind <see cref="SpawnKinds.ArtifactHold"/>, id-only <see cref="NetAnchor"/>, authority =
    /// the user); receivers instantiate the same spawn asset, whose own timer removes it.</item>
    /// <item><b>Amalgamator</b> (Item_Artifact_CraftCube, HandItem_Crafter):
    /// <list type="bullet">
    /// <item>Pull: the crafter drives the rigidbodies of the items it holds, but on a client those are host-owned
    /// replicated bodies (forced kinematic, following the host): they never moved. Every held body now asks for
    /// authority like a hand grab (<see cref="NetBody.OnLocalGrab"/>) and is released when the crafter lets go.</item>
    /// <item>Inputs: <c>Craft_Base.CraftObjectFromItems</c> → <c>Item.Destroy</c>. Replicated world items are already
    /// reported (ItemRemoved); level-placed denizen items (roaches, grubs) are entity-replicated only and are now
    /// reported as taken (<see cref="EntityPickups.OnLocalConsumed"/>).</item>
    /// <item>Outputs: items (denizen items too) are adopted by <see cref="Items"/> on the next frame. Denizens that
    /// are not items (explosive roach / hopper, grub sister) were never announced: the host queues them for
    /// SpawnRouting, a client asks the host to spawn them (NetSpawner.RequestSpawn, Entity kind) and drops its own
    /// copy.</item>
    /// </list></item>
    /// </list>
    /// Rho Stone (HandItem_Buff), Scissors (melee + boomerang throw) and Cryogun (replicated projectile, ice handholds
    /// created by every copy) need nothing here: buffs / projectiles / damage go through their generic paths.
    /// </summary>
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

        // ================================================================ Remote

        internal struct SpawnerState { public Transform Root; public int Count; }

        internal static SpawnerState BeforeSpawnerStop(HandItem_Spawner s)
        {
            var st = new SpawnerState();
            if (!Net.Active || Net.Suppressed) return st;
            try { st.Root = WorldLoader.GetCurrentLevelParentRoot(); } catch { }
            st.Count = st.Root != null ? st.Root.childCount : 0;
            return st;
        }

        internal static void AfterSpawnerStop(HandItem_Spawner s, SpawnerState st)
        {
            if (!Net.Active || Net.Suppressed || st.Root == null || st.Root.childCount <= st.Count) return;
            // vanilla: Instantiate(spawnAssets[random], ...).transform.parent = root → the newest child
            var go = st.Root.GetChild(st.Root.childCount - 1).gameObject;
            if (go.GetComponent<NetObject>() != null) return;
            int index = IndexOfAsset(s.spawnAssets, go.name);
            if (index < 0) { CtLog.Warn($"[Artifacts] remote spawned {go.name}: not one of its spawn assets, not synchronised"); return; }
            string prefab = s.item != null ? s.item.prefabName : "";
            var anchor = go.AddComponent<NetAnchor>();
            RemoteHoldsPlaced++;
            var id = NetSpawner.Announce(SpawnKinds.ArtifactHold, go, anchor, w => { w.WriteString(prefab, 128); w.WriteVarUInt((uint)index); }, Net.LocalPeer);
            CtLog.Info($"[Artifacts] remote marker {go.name} placed at {go.transform.position} → {id}");
        }

        private static int IndexOfAsset(List<GameObject> assets, string instanceName)
        {
            if (assets == null) return -1;
            string n = StripClone(instanceName);
            for (int i = 0; i < assets.Count; i++)
                if (assets[i] != null && assets[i].name == n) return i;
            return -1;
        }

        private static string StripClone(string n)
        {
            if (n == null) return "";
            int i = n.IndexOf("(Clone)", StringComparison.Ordinal);
            return (i >= 0 ? n.Substring(0, i) : n).Trim();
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
            go.AddComponent<NetAnchor>();
            RemoteHoldsReceived++;
            return go;
        }

        // ================================================================ Amalgamator: pull

        private static readonly AccessTools.FieldRef<HandItem_Crafter, List<GameEntity>> Picked =
            AccessTools.FieldRefAccess<HandItem_Crafter, List<GameEntity>>("pickedupEntities");

        private static readonly Dictionary<HandItem_Crafter, HashSet<NetBody>> _pulled = new Dictionary<HandItem_Crafter, HashSet<NetBody>>();
        private static readonly HashSet<NetBody> _seen = new HashSet<NetBody>();
        private static readonly List<NetBody> _drop = new List<NetBody>();

        /// <summary>HandItem_Crafter.Update / StopUse postfix: held bodies are grabbed, the others released.</summary>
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

        /// <summary>A crafter destroyed while holding (dropped, run end): release what it held.</summary>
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

        // ================================================================ Amalgamator: outputs

        /// <summary>Client: crafted denizens the host spawns instead; the local copies go at the end of TryCraft.</summary>
        private static readonly List<GameObject> _craftedHere = new List<GameObject>();

        /// <summary>Replaces <c>Object.Instantiate&lt;T&gt;(prefab, pos, rot, parent)</c> in HandItem_Crafter.TryCraft.</summary>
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
            if (go == null || go.GetComponent<Item_Object>() != null) return;   // items (denizen items too): Items adoption
            var ge = go.GetComponent<GameEntity>();
            if (ge == null || !EntityFamilies.IsReplicated(EntityFamilies.Of(ge))) return;
            if (Net.IsHost)
            {
                SpawnCapture.Queue(go);   // announced at the end of the frame (after TryCraft's scale tween setup)
                CraftedEntitiesAnnounced++;
                CtLog.Info($"[Artifacts] crafted denizen {go.name}: announced");
                return;
            }
            var pgo = GoOf(prefab);
            string pid = ge.entityPrefabID ?? "";
            string pname = pgo != null ? pgo.name : StripClone(go.name);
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

        /// <summary>HandItem_Crafter.TryCraft postfix: drop the local copies of host-spawned crafts.</summary>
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

    // ------------------------------------------------------------------------ patches

    [HarmonyPatch(typeof(HandItem_Spawner), nameof(HandItem_Spawner.StopUse))]
    internal static class Patch_HandItem_Spawner_StopUse
    {
        private static void Prefix(HandItem_Spawner __instance, out Artifacts.SpawnerState __state) => __state = Artifacts.BeforeSpawnerStop(__instance);

        private static void Postfix(HandItem_Spawner __instance, Artifacts.SpawnerState __state)
        {
            try { Artifacts.AfterSpawnerStop(__instance, __state); } catch (Exception e) { CtLog.Error("[Artifacts] remote", e); }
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
