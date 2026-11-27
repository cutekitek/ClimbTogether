using System;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    // All patches fall through to vanilla when !Net.Active (single player unaffected).

    /// <summary>
    /// CL_GameManager.Die: in a session the per-player death never runs the vanilla flow (score screen / disk-save
    /// ReviveSequence with StopAllEvents + ClearCurrentGenerator + LoadSave, which would wreck the shared world).
    /// Game over is run by DeathFlow.RunVanillaGameOver when the host says everyone is dead.
    /// Critical: if this anchor is missing, one death would end/reload the run for one machine only.
    /// </summary>
    [CriticalPatch]
    [HarmonyPatch(typeof(CL_GameManager), nameof(CL_GameManager.Die))]
    internal static class Patch_GameManager_Die
    {
        private static bool Prefix(string type)
        {
            if (!Net.Active) return true;
            // Scripted deaths (ChangeState("die")) arrive here without a Kill: convert them into a real player kill.
            DeathFlow.OnSuppressedDie(type);
            return false;
        }
    }

    /// <summary>ENT_Player.Kill: detect the local player's death (after vanilla Kill ran; Die is suppressed above).</summary>
    [HarmonyPatch(typeof(ENT_Player), nameof(ENT_Player.Kill), new[] { typeof(string), typeof(Damageable.DamageInfo) })]
    internal static class Patch_ENT_Player_Kill
    {
        private static void Prefix(ENT_Player __instance, out bool __state) => __state = __instance != null && __instance.dead;

        private static void Postfix(ENT_Player __instance, string type, Damageable.DamageInfo damageInfo, bool __state)
        {
            if (!Net.Active || __state || __instance == null || !__instance.dead) return;
            if (__instance != ENT_Player.playerObject) return;
            // Not gated on Net.Suppressed: the owner's own death is never an echo, even when a forwarded hit caused it.
            try { DeathFlow.OnLocalDeath(__instance, type, damageInfo); }
            catch (Exception e) { CtLog.Error("[Players] OnLocalDeath", e); }
        }
    }

    /// <summary>
    /// ENT_Player.Damage: tell peers the real player was hurt (puppet flash, logs). The prefix remembers the attacker for
    /// the killcam (a lethal hit runs Kill from inside Damage, i.e. before the postfix).
    /// </summary>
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

    /// <summary>
    /// ENT_Player.Teleport(Vector3): every player teleport funnels through it (Teleport(pos, rot, keep) → base →
    /// virtual Teleport(pos)). Peers snap the puppet instead of interpolating across the map.
    /// </summary>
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

    /// <summary>CL_CameraControl.LateUpdate writes shake into the camera transform; skip it while spectating.</summary>
    [HarmonyPatch(typeof(CL_CameraControl), "LateUpdate")]
    internal static class Patch_CL_CameraControl_LateUpdate
    {
        private static bool Prefix() => !(Net.Active && Spectator.Active);
    }
}
