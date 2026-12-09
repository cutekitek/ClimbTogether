using System;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    public static class EggSacks
    {
        public const float MaxHitDistance = 90f;
        public static int HitsForwarded, HitsApplied;

        private static readonly AccessTools.FieldRef<ENV_TickEggSack, bool> HasSpawned = AccessTools.FieldRefAccess<ENV_TickEggSack, bool>("hasSpawned");

        internal static bool GetHasSpawned(ENV_TickEggSack s) => HasSpawned(s);

        internal static void WriteJoin(BitWriter w)
        {
            var spent = new System.Collections.Generic.List<uint>();
            foreach (var s in UnityEngine.Object.FindObjectsByType<ENV_TickEggSack>(FindObjectsSortMode.None))
                if (s != null && (!s.canSpawn || HasSpawned(s)) && StaticIds.TryGet(s.transform, out var id) && id.IsStatic) spent.Add(id.Value);
            w.WriteVarUInt((uint)spent.Count);
            foreach (var v in spent) w.WriteVarUInt(v);
        }

        internal static void ReadJoin(BitReader r)
        {
            uint n = r.ReadVarUInt();
            if (n > 100000) { r.MarkOverflow(); return; }
            for (uint i = 0; i < n && !r.Overflow; i++)
            {
                var id = new NetId(r.ReadVarUInt());
                if (!StaticIds.TryResolve(id, out var t) || t == null) continue;
                var sack = t.GetComponent<ENV_TickEggSack>();
                if (sack == null || !sack.canSpawn) continue;
                try { using (Net.Suppress()) sack.Damage(Damageable.DamageInfo.CreateDamageInfo(1f, "")); }
                catch (Exception e) { CtLog.Debug("[Entities] egg sack join: " + e.Message); }
            }
        }

        internal static void Send(ENV_TickEggSack s, byte kind)
        {
            if (!Net.Active || s == null || !StaticIds.TryGet(s.transform, out var id)) return;
            var m = new EggSackMsg { Id = id, Kind = kind };
            if (kind == EggSackMsg.KindHitRequest) { Net.Send(m, Target.Host, Delivery.Reliable); HitsForwarded++; }
            else Net.Send(m, Target.Others, Delivery.Reliable);
        }

        internal static void OnMessage(EggSackMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal || !StaticIds.TryResolve(m.Id, out var t) || t == null) return;
            var sack = t.GetComponent<ENV_TickEggSack>();
            if (sack == null) return;
            try
            {
                if (m.Kind == EggSackMsg.KindHitRequest)
                {
                    if (!Net.IsHost) return;
                    var sender = PlayerRegistry.Get(ctx.Sender);
                    if (sender == null || Vector3.Distance(sender.Position, sack.transform.position) > MaxHitDistance) return;
                    var info = Damageable.DamageInfo.CreateDamageInfo(1f, "");
                    info.sourceEntity = sender.Entity;
                    info.position = sack.transform.position;
                    if (sack.Damage(info)) HitsApplied++;
                    return;
                }
                if (!ctx.FromHost || Net.IsHost) return;
                using (Net.Suppress())
                {
                    if (m.Kind == EggSackMsg.KindDamaged)
                    {
                        if (!sack.canSpawn) return;
                        sack.Damage(Damageable.DamageInfo.CreateDamageInfo(1f, ""));
                    }
                    else if (m.Kind == EggSackMsg.KindSpawnStart && !HasSpawned(sack))
                    {
                        HasSpawned(sack) = true;
                        sack.onSpawnStartEvent?.Invoke();
                    }
                }
            }
            catch (Exception e) { CtLog.Debug("[Entities] egg sack: " + e.Message); }
        }
    }

    [HarmonyPatch]
    internal static class EggSackSyncPatches
    {
        [HarmonyPatch(typeof(ENV_TickEggSack), nameof(ENV_TickEggSack.Damage))]
        [HarmonyPrefix]
        private static void DamagePrefix(ENV_TickEggSack __instance, out bool __state)
        {
            __state = __instance != null && __instance.canSpawn;
        }

        [HarmonyPatch(typeof(ENV_TickEggSack), nameof(ENV_TickEggSack.Damage))]
        [HarmonyPostfix]
        private static void DamagePostfix(ENV_TickEggSack __instance, bool __result, bool __state)
        {
            if (!Net.Active || Net.Suppressed || !__state || !__result) return;
            EggSacks.Send(__instance, Net.IsHost ? EggSackMsg.KindDamaged : EggSackMsg.KindHitRequest);
        }

        [HarmonyPatch(typeof(ENV_TickEggSack), "Update")]
        [HarmonyPrefix]
        private static void UpdatePrefix(ENV_TickEggSack __instance, out bool __state)
        {
            __state = Net.IsHost && __instance != null && EggSacks.GetHasSpawned(__instance);
        }

        [HarmonyPatch(typeof(ENV_TickEggSack), "Update")]
        [HarmonyPostfix]
        private static void UpdatePostfix(ENV_TickEggSack __instance, bool __state)
        {
            if (!Net.IsHost || __instance == null || __state || !EggSacks.GetHasSpawned(__instance)) return;
            EggSacks.Send(__instance, EggSackMsg.KindSpawnStart);
        }
    }
}
