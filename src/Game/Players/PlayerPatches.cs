using System;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Players
{

    [CriticalPatch]
    [HarmonyPatch(typeof(CL_GameManager), nameof(CL_GameManager.Die))]
    internal static class Patch_GameManager_Die
    {
        private static bool Prefix(string type)
        {
            if (!Net.Active) return true;
            DeathFlow.OnSuppressedDie(type);
            return false;
        }
    }

    [HarmonyPatch(typeof(ENT_Player), nameof(ENT_Player.Kill), new[] { typeof(string), typeof(Damageable.DamageInfo) })]
    internal static class Patch_ENT_Player_Kill
    {
        private static void Prefix(ENT_Player __instance, out bool __state) => __state = __instance != null && __instance.dead;

        private static void Postfix(ENT_Player __instance, string type, Damageable.DamageInfo damageInfo, bool __state)
        {
            if (!Net.Active || __state || __instance == null || !__instance.dead) return;
            if (__instance != ENT_Player.playerObject) return;
            try { DeathFlow.OnLocalDeath(__instance, type, damageInfo); }
            catch (Exception e) { CtLog.Error("[Players] OnLocalDeath", e); }
        }
    }

    [HarmonyPatch(typeof(ENT_Player), nameof(ENT_Player.Damage), new[] { typeof(Damageable.DamageInfo) })]
    internal static class Patch_ENT_Player_Damage
    {
        private static void Prefix(ENT_Player __instance, Damageable.DamageInfo info)
        {
            if (!Net.Active || info == null || __instance != ENT_Player.playerObject || __instance.dead) return;
            try { Killcam.RecordHit(info); } catch (Exception e) { CtLog.Debug("[Players] killcam hit: " + e.Message); }
        }

        private static void Postfix(ENT_Player __instance, Damageable.DamageInfo info)
        {
            if (!Net.Active || info == null || info.amount <= 0f || __instance != ENT_Player.playerObject) return;
            float hp = __instance.maxHealth > 0f ? Mathf.Clamp01(__instance.health / __instance.maxHealth) : 0f;
            Net.Send(new DamageTakenMsg { Amount = info.amount, Type = info.type ?? "", HealthAfter = hp }, Target.Others, Delivery.Reliable);
        }
    }

    [HarmonyPatch(typeof(ENT_Player), nameof(ENT_Player.Teleport), new[] { typeof(Vector3) })]
    internal static class Patch_ENT_Player_Teleport
    {
        private static void Postfix(ENT_Player __instance)
        {
            if (!Net.Active || __instance != ENT_Player.playerObject) return;
            ushort lvl = LevelSpace.ToLocal(__instance.transform.position, out var local);
            Net.Send(new TeleportedMsg { Level = lvl, LocalPos = local }, Target.Others, Delivery.Reliable);
            LocalPlayerSync.ForceResend();
        }
    }

    [HarmonyPatch(typeof(CL_CameraControl), "LateUpdate")]
    internal static class Patch_CL_CameraControl_LateUpdate
    {
        private static bool Prefix() => !(Net.Active && Spectator.Active);
    }
}
