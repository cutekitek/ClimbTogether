using System;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    /// <summary>
    /// ENV_TickEggSack across peers (static, level-placed sacks only; identified by <see cref="StaticIds"/>).
    /// <list type="bullet">
    /// <item>Client hit (<c>Damage</c>): applied locally for instant feedback and forwarded to the host
    /// (<see cref="EggSackMsg.KindHitRequest"/>), which applies it to its copy (its onDamageEvent spawns the ticks,
    /// announced by SpawnCapture).</item>
    /// <item>Host: a damage or a proximity burst start is broadcast; clients replay the UnityEvent on their copy as
    /// presentation (their SpawnTicks stays skipped, see <c>TickEggSackPatches</c>).</item>
    /// </list>
    /// </summary>
    public static class EggSacks
    {
        public const float MaxHitDistance = 90f;
        public static int HitsForwarded, HitsApplied;

        private static readonly AccessTools.FieldRef<ENV_TickEggSack, bool> HasSpawned = AccessTools.FieldRefAccess<ENV_TickEggSack, bool>("hasSpawned");

        internal static bool GetHasSpawned(ENV_TickEggSack s) => HasSpawned(s);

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
                    if (sack.Damage(info)) HitsApplied++; // postfix broadcasts KindDamaged
                    return;
                }
                if (!ctx.FromHost || Net.IsHost) return;
                using (Net.Suppress())
                {
                    if (m.Kind == EggSackMsg.KindDamaged)
                    {
                        if (!sack.canSpawn) return; // already burst locally (own hit)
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

        /// <summary>Host: the proximity check flipped hasSpawned (the burst coroutine starts) → tell clients.</summary>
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
