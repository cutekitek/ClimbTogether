using System;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Events;

namespace ClimbTogether.Game.Interact
{
    // ======================= rope =======================

    [HarmonyPatch(typeof(CL_Handhold_Rope), nameof(CL_Handhold_Rope.Interact), new[] { typeof(Clickable.InteractionInfo) })]
    internal static class Patch_CL_Handhold_Rope_Interact
    {
        private static void Postfix(CL_Handhold_Rope __instance)
        {
            try { Ropes.AfterGrab(__instance); } catch (Exception e) { CtLog.Error("[Ropes] grab", e); }
        }
    }

    [HarmonyPatch(typeof(ENV_Rope), "FixedUpdate")]
    internal static class Patch_ENV_Rope_FixedUpdate
    {
        private static void Prefix(ENV_Rope __instance) { if (Net.Active) Ropes.BeforeRopeFixedUpdate(__instance); }
    }

    // ======================= bear trap =======================

    [HarmonyPatch(typeof(ENV_BearTrap), nameof(ENV_BearTrap.TryGrabEntity))]
    internal static class Patch_ENV_BearTrap_TryGrabEntity
    {
        private static bool Prefix(ENV_BearTrap __instance, Transform t, out GameEntity __state)
        {
            __state = __instance.grabbedEntity;
            return Traps.BeforeGrab(__instance, t);
        }

        private static void Postfix(ENV_BearTrap __instance, GameEntity __state)
        {
            try { Traps.AfterGrab(__instance, __state); } catch (Exception e) { CtLog.Error("[Traps] grab", e); }
        }
    }

    [HarmonyPatch(typeof(ENV_BearTrap), nameof(ENV_BearTrap.ReleaseGrapple))]
    internal static class Patch_ENV_BearTrap_ReleaseGrapple
    {
        private static void Prefix(ENV_BearTrap __instance, out Traps.ReleaseState __state) => __state = Traps.BeforeRelease(__instance);
        private static void Postfix(ENV_BearTrap __instance, Traps.ReleaseState __state)
        {
            try { Traps.AfterRelease(__instance, __state); } catch (Exception e) { CtLog.Error("[Traps] release", e); }
        }
    }

    [HarmonyPatch(typeof(ENV_BearTrap), nameof(ENV_BearTrap.Damage))]
    internal static class Patch_ENV_BearTrap_Damage
    {
        private static void Prefix(ENV_BearTrap __instance, Damageable.DamageInfo info)
        {
            try { Traps.BeforeDamage(__instance, info); } catch (Exception e) { CtLog.Error("[Traps] damage", e); }
        }
    }

    [HarmonyPatch(typeof(ENV_BearTrap), nameof(ENV_BearTrap.Kill))]
    internal static class Patch_ENV_BearTrap_Kill
    {
        private static void Prefix(ENV_BearTrap __instance, out bool __state) => __state = __instance.dead;
        private static void Postfix(ENV_BearTrap __instance, bool __state)
        {
            try { Traps.AfterKill(__instance, __state); } catch (Exception e) { CtLog.Error("[Traps] kill", e); }
        }
    }

    // ======================= electrifier =======================

    [HarmonyPatch]
    internal static class Patch_ENV_Electrifier_State
    {
        [HarmonyPatch(typeof(ENV_Electrifier), nameof(ENV_Electrifier.Activate))]
        [HarmonyPostfix]
        private static void Activate(ENV_Electrifier __instance) => Changed(__instance);

        [HarmonyPatch(typeof(ENV_Electrifier), nameof(ENV_Electrifier.Deactivate))]
        [HarmonyPostfix]
        private static void Deactivate(ENV_Electrifier __instance) => Changed(__instance);

        [HarmonyPatch(typeof(ENV_Electrifier), nameof(ENV_Electrifier.ToggleActivated))]
        [HarmonyPostfix]
        private static void Toggle(ENV_Electrifier __instance) => Changed(__instance);

        private static void Changed(ENV_Electrifier e)
        {
            if (!Net.Active) return;
            if (Net.IsHost) WorldStates.Record(e, WorldStateKind.Electrifier, e.active ? 1 : 0);
            else WorldStates.ScheduleReconcile(e);
        }
    }

    // ======================= lamps =======================

    [HarmonyPatch]
    internal static class Patch_CL_Lamp_Fade
    {
        [HarmonyPatch(typeof(CL_Lamp), nameof(CL_Lamp.FadeIn))]
        [HarmonyPostfix]
        private static void FadeIn(CL_Lamp __instance) => Changed(__instance);

        [HarmonyPatch(typeof(CL_Lamp), nameof(CL_Lamp.FadeOut))]
        [HarmonyPostfix]
        private static void FadeOut(CL_Lamp __instance) => Changed(__instance);

        [HarmonyPatch(typeof(CL_Lamp), nameof(CL_Lamp.FadeTo))]
        [HarmonyPostfix]
        private static void FadeTo(CL_Lamp __instance) => Changed(__instance);

        [HarmonyPatch(typeof(CL_Lamp), nameof(CL_Lamp.InstantFade))]
        [HarmonyPostfix]
        private static void InstantFade(CL_Lamp __instance) => Changed(__instance);

        private static void Changed(CL_Lamp l)
        {
            if (Net.IsHost && Application.isPlaying) WorldStates.Record(l, WorldStateKind.Lamp, Mathf.RoundToInt(l.fadeTarget * 1000f));
        }
    }

    // ======================= radio =======================

    [HarmonyPatch]
    internal static class Patch_ENV_Radio_State
    {
        [HarmonyPatch(typeof(ENV_Radio), nameof(ENV_Radio.Play))]
        [HarmonyPostfix]
        private static void Play(ENV_Radio __instance) { if (Net.IsHost) WorldStates.Record(__instance, WorldStateKind.Radio, WorldStates.RadioValue(__instance, true)); }

        [HarmonyPatch(typeof(ENV_Radio), nameof(ENV_Radio.Stop))]
        [HarmonyPostfix]
        private static void Stop(ENV_Radio __instance) { if (Net.IsHost) WorldStates.Record(__instance, WorldStateKind.Radio, -1); }
    }

    // ======================= denizen security lockout =======================

    /// <summary>
    /// Clients never decide that a lockout is cleared (their denizens are puppets that may be missing or late):
    /// the "all killed" outputs are muted during the client's own evaluation and the host's verdict is applied
    /// through WorldStates. onTargetAcquired (aiming visuals) still runs locally.
    /// </summary>
    [HarmonyPatch(typeof(ENV_DenizenSecurityLockout), nameof(ENV_DenizenSecurityLockout.GetTaggedObjectsInBounds))]
    internal static class Patch_ENV_DenizenSecurityLockout_Check
    {
        internal struct Stash { public bool Muted; public bool WasFinished; public UnityEvent Ev; public Action Act; }

        private static void Prefix(ENV_DenizenSecurityLockout __instance, out Stash __state)
        {
            __state = default;
            __state.WasFinished = WorldStates.LockoutFinished(__instance);
            if (!Net.IsClient || Net.Suppressed || __state.WasFinished) return;
            __state.Muted = true;
            __state.Ev = __instance.onAllEntitiesKilled;
            __state.Act = __instance._OnAllEntitiesKilled;
            __instance.onAllEntitiesKilled = new UnityEvent();
            __instance._OnAllEntitiesKilled = null;
        }

        private static void Postfix(ENV_DenizenSecurityLockout __instance, Stash __state)
        {
            if (__state.Muted)
            {
                __instance.onAllEntitiesKilled = __state.Ev;
                __instance._OnAllEntitiesKilled = __state.Act;
                WorldStates.LockoutFinished(__instance) = false;     // wait for the host
                return;
            }
            if (Net.IsHost && !__state.WasFinished && WorldStates.LockoutFinished(__instance))
                WorldStates.Record(__instance, WorldStateKind.Lockout, 1);
        }

        private static Exception Finalizer(ENV_DenizenSecurityLockout __instance, Stash __state, Exception __exception)
        {
            if (__exception != null && __state.Muted && __instance != null)
            {
                __instance.onAllEntitiesKilled = __state.Ev;
                __instance._OnAllEntitiesKilled = __state.Act;
            }
            return __exception;
        }
    }

    // ======================= warp fissure =======================

    [HarmonyPatch(typeof(ENV_WarpFissure), nameof(ENV_WarpFissure.PeekFissure))]
    internal static class Patch_ENV_WarpFissure_Peek
    {
        private static void Prefix(ENV_WarpFissure __instance, out int __state) => __state = Devices2.FissureLevel(__instance);
        private static void Postfix(ENV_WarpFissure __instance, int __state) => Devices2.AfterFissureChange(__instance, __state, FissureEventKind.Peek);
    }

    [HarmonyPatch(typeof(ENV_WarpFissure), nameof(ENV_WarpFissure.OpenFissure))]
    internal static class Patch_ENV_WarpFissure_Open
    {
        private static void Prefix(ENV_WarpFissure __instance, out int __state) => __state = Devices2.FissureLevel(__instance);
        private static void Postfix(ENV_WarpFissure __instance, int __state) => Devices2.AfterFissureChange(__instance, __state, FissureEventKind.Open);
    }

    [HarmonyPatch(typeof(ENV_WarpFissure), nameof(ENV_WarpFissure.OnBlinkTeleport))]
    internal static class Patch_ENV_WarpFissure_OnBlinkTeleport
    {
        private static void Postfix(ENV_WarpFissure __instance) => Devices2.AfterBlinkTeleport(__instance);
    }

    // ======================= jump pad =======================

    [HarmonyPatch(typeof(ENV_JumpPad), nameof(ENV_JumpPad.Jump))]
    internal static class Patch_ENV_JumpPad_Jump
    {
        private static bool Prefix(ENV_JumpPad __instance, Transform t) => Devices2.BeforeJump(__instance, t);
    }

    // ======================= computer apps =======================

    [HarmonyPatch(typeof(App_Unlocker), nameof(App_Unlocker.Unlock))]
    internal static class Patch_App_Unlocker_Unlock
    {
        private static void Prefix(App_Unlocker __instance, out bool __state) => __state = Devices2.UnlockerUnlocked(__instance);
        private static void Postfix(App_Unlocker __instance, bool __state)
        {
            try { Devices2.AfterUnlock(__instance, __state); } catch (Exception e) { CtLog.Error("[Computer] unlock", e); }
        }
    }

    [HarmonyPatch(typeof(App_FrequencyUnlocker), "Start")]
    internal static class Patch_App_FrequencyUnlocker_Start
    {
        private static void Postfix(App_FrequencyUnlocker __instance) { if (Net.Active) Devices2.FrequencyStarted(__instance); }
    }

    [HarmonyPatch(typeof(App_FrequencyUnlocker), "Update")]
    internal static class Patch_App_FrequencyUnlocker_Update
    {
        private static void Postfix(App_FrequencyUnlocker __instance)
        {
            if (!Net.Active) return;
            try { Devices2.FrequencyTick(__instance); } catch (Exception e) { CtLog.Error("[Computer] frequency", e); }
        }
    }
}
