using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{


    [HarmonyPatch(typeof(Inventory), nameof(Inventory.AddItemToHand), new[] { typeof(Item), typeof(ENT_Player.Hand) })]
    [CriticalPatch]
    internal static class Patch_Inventory_AddItemToHand
    {
        private static bool Prefix(Inventory __instance, Item i) => Items.BeforeAddToHand(__instance, i);
    }

    [HarmonyPatch(typeof(Inventory), nameof(Inventory.DropItemIntoWorld))]
    internal static class Patch_Inventory_DropItemIntoWorld
    {
        private static void Postfix(Inventory __instance, Item item)
        {
            try { Items.AfterDropIntoWorld(__instance, item); } catch (Exception e) { CtLog.Error("[Items] drop", e); }
        }
    }

    [HarmonyPatch(typeof(Item), nameof(Item.Destroy))]
    internal static class Patch_Item_Destroy
    {
        private static void Prefix(Item __instance, out NetId __state)
        {
            __state = NetId.None;
            if (!Net.Active || __instance.hasBeenDestroyed) return;
            var ni = Items.WorldItemOf(__instance);
            if (ni != null) __state = ni.Id;
            else try { Items.BeforeWorldDenizenDestroyed(__instance); } catch (Exception e) { CtLog.Error("[Items] denizen destroy", e); }
        }

        private static void Postfix(NetId __state)
        {
            if (__state.IsNone) return;
            try { Items.AfterWorldItemDestroyed(__state); } catch (Exception e) { CtLog.Error("[Items] destroy", e); }
        }
    }

    [HarmonyPatch(typeof(Item), nameof(Item.Use))]
    internal static class Patch_Item_Use
    {
        private static void Postfix(Item __instance) { if (Net.Active) Items.SendUse(__instance, ItemUseKind.Use); }
    }

    [HarmonyPatch(typeof(Item), nameof(Item.StopUse))]
    internal static class Patch_Item_StopUse
    {
        private static void Postfix(Item __instance) { if (Net.Active) Items.SendUse(__instance, ItemUseKind.StopUse); }
    }

    [HarmonyPatch(typeof(HandItem_Food), nameof(HandItem_Food.Eat))]
    internal static class Patch_HandItem_Food_Eat
    {
        private static void Postfix(HandItem_Food __instance) { if (Net.Active) Items.SendUse(__instance.item, ItemUseKind.Eat); }
    }

    [HarmonyPatch(typeof(Item_Object), nameof(Item_Object.Start))]
    internal static class Patch_Item_Object_Start
    {
        private static void Postfix(Item_Object __instance) { if (Net.Active) Items.QueueAdopt(__instance.gameObject); }
    }


    [HarmonyPatch(typeof(CL_Prop), "Awake")]
    internal static class Patch_CL_Prop_Awake
    {
        private static void Postfix(CL_Prop __instance)
        {
            if (Net.IsClient && (Net.Suppressed || InteractScope.Mirroring)) Items.SuppressedBirths.Add(__instance.gameObject.GetInstanceID());
        }
    }

    [HarmonyPatch(typeof(CL_Prop), nameof(CL_Prop.Start))]
    internal static class Patch_CL_Prop_Start
    {
        private static void Postfix(CL_Prop __instance)
        {
            if (Net.Active && __instance.GetComponent<Item_Object>() == null) Items.QueueAdopt(__instance.gameObject);
        }
    }

    [HarmonyPatch(typeof(CL_Prop), nameof(CL_Prop.TickUpdate))]
    internal static class Patch_CL_Prop_TickUpdate
    {
        private static bool Prefix(CL_Prop __instance) => Props.TickUpdate(__instance);
    }

    [HarmonyPatch(typeof(CL_Prop), nameof(CL_Prop.Damage))]
    internal static class Patch_CL_Prop_Damage
    {
        private static bool Prefix(CL_Prop __instance, Damageable.DamageInfo info, ref bool __result) => Props.BeforeDamage(__instance, info, ref __result);
    }

    [HarmonyPatch(typeof(CL_Prop), nameof(CL_Prop.Kill))]
    internal static class Patch_CL_Prop_Kill
    {
        private static bool Prefix(CL_Prop __instance, out bool __state)
        {
            __state = __instance.dead;
            return Props.BeforeKill(__instance);
        }

        private static void Postfix(CL_Prop __instance, bool __state)
        {
            if (Net.IsHost && !__state) Props.AfterKill(__instance);
        }
    }

    [HarmonyPatch(typeof(CL_Prop), nameof(CL_Prop.Interact))]
    internal static class Patch_CL_Prop_Interact
    {
        private static void Postfix(CL_Prop __instance, Clickable.InteractionInfo info) { if (Net.Active) Props.OnGrab(__instance, info); }
    }

    [HarmonyPatch(typeof(CL_Prop), nameof(CL_Prop.StopInteract))]
    internal static class Patch_CL_Prop_StopInteract
    {
        private static void Postfix(CL_Prop __instance) { if (Net.Active) Props.OnRelease(__instance); }
    }


    [HarmonyPatch(typeof(CL_Handhold_Breakable), nameof(CL_Handhold_Breakable.Break))]
    internal static class Patch_CL_Handhold_Breakable_Break
    {
        private static void Postfix(CL_Handhold_Breakable __instance) { if (Net.Active) Handholds.AfterBreak(__instance); }
    }

    [HarmonyPatch(typeof(CL_Handhold), "FixedUpdate")]
    internal static class Patch_CL_Handhold_FixedUpdate
    {
        private static void Prefix(CL_Handhold __instance, out NetId __state)
        {
            __state = NetId.None;
            if (Handholds.WillPitonBreak(__instance)) InteractScope.TryGetId(__instance, out __state);
        }

        private static void Postfix(CL_Handhold __instance, NetId __state)
        {
            if (!__state.IsNone) Handholds.AfterPitonBreak(__instance, __state);
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            => SpawnedItems.Transpile(instructions, "CL_Handhold.FixedUpdate");
    }

    [HarmonyPatch(typeof(CL_Handhold), nameof(CL_Handhold.HammerIn))]
    internal static class Patch_CL_Handhold_HammerIn
    {
        private static void Postfix(CL_Handhold __instance, float amount) { if (Net.Active) Handholds.AfterHammer(__instance, amount); }
    }

    [HarmonyPatch(typeof(CL_Handhold), nameof(CL_Handhold.Interact))]
    internal static class Patch_CL_Handhold_Interact
    {
        private static void Postfix(CL_Handhold __instance, Clickable.InteractionInfo info) { if (Net.Active) Handholds.AfterGrab(__instance, info); }
    }

    [HarmonyPatch(typeof(CL_Handhold), nameof(CL_Handhold.StopInteract))]
    internal static class Patch_CL_Handhold_StopInteract
    {
        private static void Postfix(CL_Handhold __instance) { if (Net.Active && !Net.Suppressed) Handholds.AfterStopInteract(__instance); }
    }

    [HarmonyPatch(typeof(HandholdModule_GrantItemOnRelease), nameof(HandholdModule_GrantItemOnRelease.GiveItem))]
    internal static class Patch_GrantItemOnRelease_GiveItem
    {
        private static void Prefix(HandholdModule_GrantItemOnRelease __instance, out bool __state) => __state = Handholds.GrantDone(__instance);

        private static void Postfix(HandholdModule_GrantItemOnRelease __instance, bool __state)
        {
            try { Handholds.AfterGrant(__instance, __state); } catch (Exception e) { CtLog.Error("[Handholds] piton pull", e); }
        }
    }

    [HarmonyPatch(typeof(HandItem_Piton), nameof(HandItem_Piton.PitonHit))]
    internal static class Patch_HandItem_Piton_PitonHit
    {
        private static void Prefix(HandItem_Piton __instance, out Handholds.PitonState __state) => __state = Handholds.BeforePitonHit(__instance);

        private static void Postfix(HandItem_Piton __instance, Handholds.PitonState __state)
        {
            try { Handholds.AfterPitonHit(__instance, __state); } catch (Exception e) { CtLog.Error("[Handholds] piton", e); }
        }
    }


    [HarmonyPatch(typeof(CL_Button), nameof(CL_Button.Interact), new[] { typeof(Clickable.InteractionInfo) })]
    internal static class Patch_CL_Button_Interact
    {
        private static bool Prefix(CL_Button __instance, out Clickables.PressState __state)
        {
            __state = default;
            if (HostOnlyTriggers.BlocksLocal(__instance)) { HostOnlyTriggers.Refuse(__instance); return false; }
            if (!Hatches.BeforePress(__instance)) return false;
            if (!Lifts.BeforePress(__instance)) return false;
            if (!DoorSwitches.BeforePress(__instance)) return false;
            __state = Clickables.BeforeButton(__instance);
            return true;
        }

        private static Exception Finalizer(Exception __exception, CL_Button __instance, Clickables.PressState __state)
        {
            try { Clickables.AfterButton(__instance, __state); } catch (Exception e) { CtLog.Error("[Buttons] press", e); }
            return __exception;
        }
    }

    [HarmonyPatch(typeof(CL_HoldButton), nameof(CL_HoldButton.Interact), new[] { typeof(Clickable.InteractionInfo) })]
    internal static class Patch_CL_HoldButton_Interact
    {
        private static void Prefix(CL_HoldButton __instance, out bool __state)
        {
            __state = Clickables.BeforeHoldStart(__instance);
            if (__state) InteractScope.EnterMirror();
        }

        private static Exception Finalizer(Exception __exception, bool __state)
        {
            if (__state) InteractScope.ExitMirror();
            return __exception;
        }
    }

    [HarmonyPatch(typeof(CL_HoldButton), nameof(CL_HoldButton.StopInteract))]
    internal static class Patch_CL_HoldButton_StopInteract
    {
        private static void Prefix(CL_HoldButton __instance, out bool __state)
        {
            __state = Clickables.BeforeHoldStop(__instance);
            if (__state) InteractScope.EnterMirror();
        }

        private static Exception Finalizer(Exception __exception, bool __state)
        {
            if (__state) InteractScope.ExitMirror();
            return __exception;
        }
    }

    [HarmonyPatch(typeof(CL_HoldLever), nameof(CL_HoldLever.Update))]
    internal static class Patch_CL_HoldLever_Update_Remote
    {
        private static void Prefix(CL_HoldLever __instance, out float __state)
        {
            __state = Levers.BeforeUpdate(__instance, out var v) ? v : float.NaN;
        }

        private static void Postfix(CL_HoldLever __instance, float __state)
        {
            if (!float.IsNaN(__state)) Levers.AfterUpdate(__instance, __state);
        }
    }

    [HarmonyPatch]
    internal static class Patch_HoldUpdates_Mirror
    {
        private static System.Collections.Generic.IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(CL_HoldButton), nameof(CL_HoldButton.Update));
            yield return AccessTools.Method(typeof(CL_HoldLever), nameof(CL_HoldLever.Update));
            yield return AccessTools.Method(typeof(CL_HoldLever), "LateUpdate");
        }

        private static void Prefix(out bool __state)
        {
            __state = Net.IsClient && !Net.Suppressed;
            if (__state) InteractScope.EnterMirror();
        }

        private static Exception Finalizer(Exception __exception, bool __state)
        {
            if (__state) InteractScope.ExitMirror();
            return __exception;
        }
    }
}
