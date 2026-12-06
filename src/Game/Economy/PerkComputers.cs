using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using ClimbTogether.Networking;
using HarmonyLib;

namespace ClimbTogether.Game.Economy
{
    public static class PerkComputers
    {
        internal static readonly AccessTools.FieldRef<App_PerkPage, OS_Manager> PageOs = AccessTools.FieldRefAccess<App_PerkPage, OS_Manager>("os");
        internal static readonly AccessTools.FieldRef<App_PerkPage, PcgRandom> PageRng = AccessTools.FieldRefAccess<App_PerkPage, PcgRandom>("rng");
        private static readonly HashSet<int> _reseeded = new HashSet<int>();
        public static int LocalFlags, Reseeded;

        public static void Reset() => _reseeded.Clear();

        internal static OS_Computer_Interface ComputerOf(App_PerkPage page)
        {
            var os = page != null ? PageOs(page) : null;
            return os != null ? os.worldInterface : null;
        }

        internal static string SwapIn(OS_Computer_Interface pc)
        {
            if (!Net.IsClient || pc == null || string.IsNullOrEmpty(pc.computerID) || pc.computerID.Contains("~ct")) return null;
            string orig = pc.computerID;
            pc.computerID = orig + "~ct" + Net.LocalPeer;
            return orig;
        }

        internal static void SwapOut(OS_Computer_Interface pc, string orig)
        {
            if (orig != null && pc != null) pc.computerID = orig;
        }

        internal static void Reseed(App_PerkPage page)
        {
            if (!Net.IsClient || page == null || !_reseeded.Add(page.GetInstanceID())) return;
            var pc = ComputerOf(page);
            ulong seed = pc != null ? unchecked(pc.rng.state * 0x9E3779B97F4A7C15UL ^ pc.rng.inc) : (ulong)Environment.TickCount;
            PageRng(page) = new PcgRandom { inc = unchecked(seed * 31UL + 7919UL * (ulong)(Net.LocalPeer + 1)) };
            Reseeded++;
        }

        public static void LocalSetGameFlag(string name, bool state, string data, bool save, bool presession)
        {
            if (!Net.Active) { CL_GameManager.SetGameFlag(name, state, data, save, presession); return; }
            LocalFlags++;
            using (Net.Suppress()) CL_GameManager.SetGameFlag(name, state, data, false, presession);
        }

        public static string Describe() => $"perkComputers localFlags={LocalFlags} reseeded={Reseeded}";
    }


    [HarmonyPatch(typeof(App_PerkPage), "GenerateCards")]
    internal static class Patch_App_PerkPage_GenerateCards
    {
        private static void Prefix(App_PerkPage __instance, out string __state)
        {
            __state = null;
            if (!Net.IsClient) return;
            PerkComputers.Reseed(__instance);
            __state = PerkComputers.SwapIn(PerkComputers.ComputerOf(__instance));
        }

        private static Exception Finalizer(App_PerkPage __instance, string __state, Exception __exception)
        {
            PerkComputers.SwapOut(PerkComputers.ComputerOf(__instance), __state);
            return __exception;
        }
    }

    [HarmonyPatch]
    internal static class Patch_App_PerkPage_Keys
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(App_PerkPage), nameof(App_PerkPage.PurchaseSelected));
            yield return AccessTools.Method(typeof(App_PerkPage), nameof(App_PerkPage.PurchaseRefresh));
            yield return AccessTools.Method(typeof(App_PerkPage), nameof(App_PerkPage.UpdateRefreshUI));
        }

        private static void Prefix(App_PerkPage __instance, out string __state)
            => __state = Net.IsClient ? PerkComputers.SwapIn(PerkComputers.ComputerOf(__instance)) : null;

        private static Exception Finalizer(App_PerkPage __instance, string __state, Exception __exception)
        {
            PerkComputers.SwapOut(PerkComputers.ComputerOf(__instance), __state);
            return __exception;
        }
    }

    [HarmonyPatch(typeof(OS_Computer_Interface), "Start")]
    internal static class Patch_OS_Computer_Interface_Start
    {
        private static void Prefix(OS_Computer_Interface __instance, out string __state)
            => __state = Net.IsClient ? PerkComputers.SwapIn(__instance) : null;

        private static Exception Finalizer(OS_Computer_Interface __instance, string __state, Exception __exception)
        {
            PerkComputers.SwapOut(__instance, __state);
            return __exception;
        }
    }

    [HarmonyPatch(typeof(App_PerkPage), nameof(App_PerkPage.PurchaseSelected))]
    internal static class Patch_App_PerkPage_PurchaseSelected_LocalFlag
    {
        private static readonly MethodInfo SetFlag = AccessTools.Method(typeof(CL_GameManager), nameof(CL_GameManager.SetGameFlag),
            new[] { typeof(string), typeof(bool), typeof(string), typeof(bool), typeof(bool) });
        private static readonly MethodInfo LocalFlag = AccessTools.Method(typeof(PerkComputers), nameof(PerkComputers.LocalSetGameFlag));

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            int n = 0;
            foreach (var ins in instructions)
            {
                if (SetFlag != null && LocalFlag != null && ins.Calls(SetFlag))
                {
                    n++;
                    ins.opcode = OpCodes.Call;
                    ins.operand = LocalFlag;
                }
                yield return ins;
            }
            if (n != 1) throw new InvalidOperationException($"App_PerkPage.PurchaseSelected: expected 1 SetGameFlag call, found {n}");
        }
    }
}
