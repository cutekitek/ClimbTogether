using System;
using ClimbTogether.Networking;
using HarmonyLib;

namespace ClimbTogether.Game.Interact
{
    // ======================= vending machine =======================

    [HarmonyPatch(typeof(ENV_VendingMachine), nameof(ENV_VendingMachine.Buy), new[] { typeof(int), typeof(bool), typeof(bool) })]
    internal static class Patch_ENV_VendingMachine_Buy
    {
        private static bool Prefix(ENV_VendingMachine __instance, int i, bool force, out int __state)
        {
            __state = Machines.PredictVend(__instance, i, force);   // host: sound to replay on clients
            return Devices.BeforeBuy(__instance, i, force);
        }

        private static void Postfix(ENV_VendingMachine __instance, int __state)
        {
            if (!Net.IsHost) return;
            Devices.Broadcast(__instance, DeviceKind.Vending);
            Machines.AfterVend(__instance, __state);
        }
    }

    [HarmonyPatch(typeof(ENV_VendingMachine), nameof(ENV_VendingMachine.Damage))]
    internal static class Patch_ENV_VendingMachine_Damage
    {
        private static bool Prefix(ENV_VendingMachine __instance, Damageable.DamageInfo info, ref bool __result)
        {
            if (!Net.IsClient) return true;
            Devices.BeforeVendorKill(__instance, info != null ? info.type : null);
            __result = false;
            return false;
        }
    }

    [HarmonyPatch(typeof(ENV_VendingMachine), nameof(ENV_VendingMachine.Kill))]
    internal static class Patch_ENV_VendingMachine_Kill
    {
        private static bool Prefix(ENV_VendingMachine __instance, string type) => !Net.IsClient || Devices.BeforeVendorKill(__instance, "explosion");
        private static void Postfix(ENV_VendingMachine __instance) { if (Net.IsHost) Devices.Broadcast(__instance, DeviceKind.Vending); }
    }

    // ======================= host-only spawning devices (skipped on clients) =======================

    [HarmonyPatch(typeof(ENV_Vendor_Disk), nameof(ENV_Vendor_Disk.SpawnDisk))]
    internal static class Patch_ENV_Vendor_Disk_SpawnDisk
    {
        private static bool Prefix() => !Net.IsClient;
    }

    [HarmonyPatch(typeof(ENV_Recycler), "Update")]
    internal static class Patch_ENV_Recycler_Update
    {
        private static bool Prefix() => !Net.IsClient;   // host recycles; its effect events are replayed (Machines)
    }

    [HarmonyPatch(typeof(ENV_ItemPrinter), nameof(ENV_ItemPrinter.CreateItem))]
    internal static class Patch_ENV_ItemPrinter_CreateItem
    {
        // client: the host prints it (Devices2), the spawned item is replicated by runtime adoption
        private static bool Prefix(ENV_ItemPrinter __instance, UnityEngine.GameObject itemObject) => Devices2.BeforePrinterCreate(__instance, itemObject);
        private static void Postfix(ENV_ItemPrinter __instance) => Devices2.AfterPrinterCreate(__instance);
    }

    [HarmonyPatch(typeof(ENV_Barterer), nameof(ENV_Barterer.TryPurchase))]
    internal static class Patch_ENV_Barterer_TryPurchase
    {
        private static bool Prefix() => !Net.IsClient;
    }

    [HarmonyPatch(typeof(ENV_RoachTrader.RoachTradeGroup), nameof(ENV_RoachTrader.RoachTradeGroup.Spawn))]
    internal static class Patch_ENV_RoachTrader_Spawn
    {
        private static bool Prefix() => !Net.IsClient;   // host generates trader stock (perk-dependent) and replicates it

        private static void Postfix(ENV_RoachTrader.RoachTradeGroup __instance)
        {
            if (!Net.IsHost) return;
            try { Bazaar.AfterSpawn(__instance); } catch (Exception e) { CtLog.Error("[Bazaar] stock", e); }
        }
    }

    [HarmonyPatch(typeof(ENV_ArtifactDevice), "Start")]
    internal static class Patch_ENV_ArtifactDevice_Start
    {
        private static bool Prefix() => !Net.IsClient;   // host rolls artifacts (local-perk dependent) and replicates them
    }

    // ======================= vehicles =======================

    [HarmonyPatch(typeof(VEH_ControlSeat), nameof(VEH_ControlSeat.StartControl))]
    internal static class Patch_VEH_ControlSeat_StartControl
    {
        private static bool Prefix(VEH_ControlSeat __instance, out bool __state)
        {
            __state = Vehicles.BeforeStart(__instance);
            return __state;
        }

        private static void Postfix(VEH_ControlSeat __instance, bool __state)
        {
            try { Vehicles.AfterStart(__instance, __state); } catch (Exception e) { CtLog.Error("[Vehicles] start", e); }
        }
    }

    [HarmonyPatch(typeof(VEH_ControlSeat), nameof(VEH_ControlSeat.EndControl))]
    internal static class Patch_VEH_ControlSeat_EndControl
    {
        private static bool Prefix(VEH_ControlSeat __instance) => Vehicles.BeforeEnd(__instance);
    }

    [HarmonyPatch(typeof(VEH_Driveable), "FixedUpdate")]
    internal static class Patch_VEH_Driveable_FixedUpdate
    {
        private static bool Prefix(VEH_Driveable __instance) => Vehicles.DriveableMayRun(__instance);
    }
}
