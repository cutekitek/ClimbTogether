using System;
using ClimbTogether.Networking;
using HarmonyLib;

namespace ClimbTogether.Game.Interact
{
    [HarmonyPatch(typeof(ENV_VendingMachine), nameof(ENV_VendingMachine.Buy), new[] { typeof(int), typeof(bool), typeof(bool) })]
    internal static class Patch_ENV_VendingMachine_Buy
    {
        private static bool Prefix(ENV_VendingMachine __instance, int i, bool force, out int __state)
        {
            __state = Machines.PredictVend(__instance, i, force);
            return Devices.BeforeBuy(__instance, i, force);
        }

        private static void Postfix(ENV_VendingMachine __instance, int __state)
        {
            if (!Net.IsHost) return;
            Devices.Broadcast(__instance, DeviceKind.Vending);
            Machines.AfterVend(__instance, __state);
        }
    }

    [HarmonyPatch(typeof(ENV_VendingMachine), nameof(ENV_VendingMachine.Start))]
    internal static class Patch_ENV_VendingMachine_Start
    {
        private static void Postfix(ENV_VendingMachine __instance)
        {
            if (Net.IsHost && Devices.Rolled(__instance)) Devices.Broadcast(__instance, DeviceKind.Vending);
        }
    }

    [HarmonyPatch(typeof(M_Level), nameof(M_Level.Initialize))]
    internal static class Patch_M_Level_Initialize_Vendors
    {
        private static void Postfix(M_Level __instance) => Devices.RollVendors(__instance.transform);
    }

    [HarmonyPatch(typeof(M_Level.SaveData), nameof(M_Level.SaveData.LoadDataIntoLevel))]
    internal static class Patch_M_Level_SaveData_LoadDataIntoLevel_Vendors
    {
        private static void Prefix(M_Level.SaveData data, M_Level targetLevel) => Devices.RollWithSavedSeed(targetLevel, data.seed);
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


    [HarmonyPatch(typeof(ENV_Vendor_Disk), nameof(ENV_Vendor_Disk.SpawnDisk))]
    internal static class Patch_ENV_Vendor_Disk_SpawnDisk
    {
        private static bool Prefix() => !Net.IsClient;
    }

    [HarmonyPatch(typeof(ENV_Recycler), "Update")]
    internal static class Patch_ENV_Recycler_Update
    {
        private static bool Prefix() => !Net.IsClient;
    }

    [HarmonyPatch(typeof(ENV_ItemPrinter), nameof(ENV_ItemPrinter.CreateItem))]
    internal static class Patch_ENV_ItemPrinter_CreateItem
    {
        private static bool Prefix(ENV_ItemPrinter __instance, UnityEngine.GameObject itemObject) => WorldDevices.BeforePrinterCreate(__instance, itemObject);
        private static void Postfix(ENV_ItemPrinter __instance) => WorldDevices.AfterPrinterCreate(__instance);
    }

    [HarmonyPatch]
    internal static class Patch_App_ItemPrinter_Finish
    {
        private static System.Reflection.MethodBase TargetMethod()
        {
            foreach (var t in typeof(App_ItemPrinter).GetNestedTypes(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public))
                foreach (var m in t.GetMethods(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.DeclaredOnly))
                    if (m.Name.Contains("<OnPurchaseUpgrade>g__Finish")) return m;
            return null;
        }

        private static bool Prepare() => TargetMethod() != null;

        private static void Prefix(object __instance)
        {
            var tr = Traverse.Create(__instance);
            WorldDevices.BeginPrint(tr.Field("<>4__this").GetValue<App_ItemPrinter>(), tr.Field("card").GetValue<App_ItemPrinter_Card>());
        }

        private static System.Exception Finalizer(System.Exception __exception)
        {
            WorldDevices.EndPrint();
            return __exception;
        }
    }

    [HarmonyPatch(typeof(ENV_Barterer), nameof(ENV_Barterer.TryPurchase))]
    internal static class Patch_ENV_Barterer_TryPurchase
    {
        private static bool Prefix() => !Net.IsClient;
    }

    [HarmonyPatch(typeof(ENV_RoachTrader.RoachTradeGroup), nameof(ENV_RoachTrader.RoachTradeGroup.Spawn))]
    internal static class Patch_ENV_RoachTrader_Spawn
    {
        private static bool Prefix() => !Net.IsClient;

        private static void Postfix(ENV_RoachTrader.RoachTradeGroup __instance)
        {
            if (!Net.IsHost) return;
            try { Bazaar.AfterSpawn(__instance); } catch (Exception e) { CtLog.Error("[Bazaar] stock", e); }
        }
    }
}
