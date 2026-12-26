using System.Collections.Generic;
using System.Globalization;
using ClimbTogether.Game.Entities;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    [NetMessage(MsgIds.InteractBase + 68, RateLimit = 10)]
    public struct GrenadeBurstMsg : INetMessage
    {
        public NetId Id; public string Prefab; public ushort Level; public Vector3 LocalPos; public Quaternion LocalRot; public uint Projectile;
        public void Write(BitWriter w) { Id.Write(w); w.WriteString(Prefab, 64); w.WriteVarUInt(Level); w.WritePos(LocalPos); w.WriteRotation(LocalRot); w.WriteVarUInt(Projectile); }
        public void Read(BitReader r) { Id = NetId.Read(r); Prefab = r.ReadString(64); Level = (ushort)r.ReadVarUInt(); LocalPos = r.ReadPos(); LocalRot = r.ReadRotation(); Projectile = r.ReadVarUInt(); }
    }

    [HarmonyPatch]
    internal static class GrenadeThrowers
    {
        private const string DataKey = "ct-thrower";

        private static readonly AccessTools.FieldRef<Projectile, Item> HitItem = AccessTools.FieldRefAccess<Projectile, Item>("hitItem");
        private static readonly List<Projectile> _carriers = new List<Projectile>();
        private static readonly Dictionary<string, GameObject> _explosions = new Dictionary<string, GameObject>();

        private static readonly HashSet<NetId> _burst = new HashSet<NetId>();

        internal struct Burst { public bool Armed, Mine; public NetId Id; public uint Projectile; }

        internal static void Init() => Net.On<GrenadeBurstMsg>(OnBurst);

        internal static void Clear() { _carriers.Clear(); _burst.Clear(); }

        internal static bool FirstBurst(NetId id) => id.IsNone || _burst.Add(id);

        [HarmonyPatch(typeof(ItemExecutionModule_Grenade), nameof(ItemExecutionModule_Grenade.SetActive))]
        [HarmonyPostfix]
        private static void Armed(Item ___item, bool b)
        {
            if (!b || !Net.Active || Net.Suppressed || ___item == null) return;
            ___item.SetFirstDataStringsofType(DataKey, Net.LocalPeer.ToString(CultureInfo.InvariantCulture));
        }

        [HarmonyPatch(typeof(Projectile), nameof(Projectile.SetHitItem))]
        [HarmonyPostfix]
        private static void Thrown(Projectile __instance)
        {
            if (!Net.Active || __instance.GetComponent<ProjectileReplica>() != null) return;
            _carriers.RemoveAll(p => p == null);
            _carriers.Add(__instance);
        }

        private static byte Thrower(Item item) =>
            byte.TryParse(item.GetFirstDataStringByType(DataKey), NumberStyles.Integer, CultureInfo.InvariantCulture, out byte peer) ? peer : NetConst.InvalidPeer;

        private static Projectile CarrierOf(Item item) => _carriers.Find(p => p != null && HitItem(p) == item);

        internal static bool InFlight(Item item) =>
            item?.executionModules != null && item.executionModules.Exists(m => m is ItemExecutionModule_Grenade) && CarrierOf(item) != null;

        [HarmonyPatch(typeof(ItemExecutionModule_Grenade), nameof(ItemExecutionModule_Grenade.Execute))]
        [HarmonyPrefix]
        private static void Exploding(ItemExecutionModule_Grenade __instance, Item ___item, out Burst __state)
        {
            __state = new Burst { Id = NetId.None };
            if (!Net.Active || ___item == null || !__instance.active || ___item.hasBeenDestroyed) return;
            var carrier = CarrierOf(___item);
            __state.Armed = true;
            __state.Id = Items.WorldItemOf(___item)?.Id ?? NetId.None;
            __state.Mine = !Net.Suppressed && (___item.inventory != null || carrier != null || Thrower(___item) == Net.LocalPeer);
            if (carrier != null) __state.Projectile = carrier.GetComponent<ProjectileOrigin>()?.Seq ?? 0;
        }

        [HarmonyPatch(typeof(ItemExecutionModule_Grenade), nameof(ItemExecutionModule_Grenade.Execute))]
        [HarmonyPostfix]
        private static void Exploded(ItemExecutionModule_Grenade __instance, Item ___item, Burst __state)
        {
            if (!__state.Armed || !___item.hasBeenDestroyed) return;
            byte thrower = __state.Mine ? Net.LocalPeer : Thrower(___item);
            FirstBurst(__state.Id);
            foreach (var explosion in Object.FindObjectsByType<UT_Explosion>(FindObjectsSortMode.None))
            {
                var root = explosion.transform.root.gameObject;
                string prefab = PrefabName.Of(root.name);
                if (root.GetComponent<ExplosionMark>() != null || (prefab != __instance.playerExplosionAsset?.name && prefab != __instance.explosionAsset?.name)) continue;
                Explosions.MarkSpawned(root, Explosions.Mode.Ambient, thrower);
                if (!__state.Mine) continue;
                ushort level = LevelSpace.ToLocal(root.transform.position, out var local);
                Net.Send(new GrenadeBurstMsg { Id = __state.Id, Prefab = prefab, Level = level, LocalPos = local, LocalRot = LevelSpace.RotToLocal(level, root.transform.rotation), Projectile = __state.Projectile }, Target.Others);
                CtLog.Info($"[Items] grenade went off {(__state.Projectile != 0 ? "in the air" : "in hand or on the ground")} at {root.transform.position:F1}: shared");
            }
        }

        private static void OnBurst(GrenadeBurstMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal || !Players.Finite.Ok(m.LocalPos)) return;
            if (m.Projectile != 0) ProjectileSync.OnEnd(new ProjectileEndMsg { Seq = m.Projectile }, ctx);
            if (!FirstBurst(m.Id)) return;
            var prefab = FindExplosion(m.Prefab);
            if (prefab == null || !LevelSpace.TryToWorld(m.Level, m.LocalPos, out var pos)) return;
            Explosions.MarkSpawned(Object.Instantiate(prefab, pos, LevelSpace.RotToWorld(m.Level, m.LocalRot)), Explosions.Mode.Ambient, ctx.Sender);
            CtLog.Info($"[Items] grenade of player {ctx.Sender} went off at {pos:F1}");
        }

        private static GameObject FindExplosion(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            if (_explosions.TryGetValue(name, out var found) && found != null) return found;
            var items = CL_AssetManager.GetFullCombinedAssetDatabase()?.itemPrefabs;
            if (items == null) return null;
            foreach (var go in items)
            {
                var modules = go != null ? go.GetComponent<Item_Object>()?.itemData?.executionModules : null;
                if (modules == null) continue;
                foreach (var module in modules)
                {
                    if (!(module is ItemExecutionModule_Grenade grenade)) continue;
                    if (grenade.explosionAsset != null) _explosions[grenade.explosionAsset.name] = grenade.explosionAsset;
                    if (grenade.playerExplosionAsset != null) _explosions[grenade.playerExplosionAsset.name] = grenade.playerExplosionAsset;
                }
            }
            return _explosions.TryGetValue(name, out found) ? found : null;
        }
    }
}
