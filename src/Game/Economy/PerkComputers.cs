using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using ClimbTogether.Networking;
using HarmonyLib;

namespace ClimbTogether.Game.Economy
{
    /// <summary>
    /// Perk computers are individual: every player has their own perk offers, rerolls and pick at every breakroom
    /// computer, and only the player who injects a perk gets it.
    /// <para>Vanilla keeps that state in session flags keyed by the computer: "recieved-&lt;computerID&gt;-perk" (perk
    /// taken: the page shows "out of perks", the injector shows plunged) and "rerolled-&lt;computerID&gt;-perk" (rerolls
    /// used). Flags are host-synced (World FlagSync), which locked a computer for everyone once one player took a perk.</para>
    /// <list type="bullet">
    /// <item>App_PerkPage sets its "recieved" flag under Net.Suppress (transpiler): local only, never requested or
    /// broadcast. Roach costs still go through the shared pool.</item>
    /// <item>Clients read and write those flags under a per-player key (computerID + "~ct" + peer), so a host flag that
    /// reaches them (join snapshot) never locks their computer. The host keeps the vanilla key.</item>
    /// <item>Clients roll their own offers: the page's RNG is re-seeded from the computer seed and the peer id.</item>
    /// <item>The computer's clickables (activate button, injector lever) are not replicated (Interact.Computers).</item>
    /// </list>
    /// </summary>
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

        /// <summary>Client: switch the computer to the per-player key for the duration of a vanilla call. Returns the
        /// original id to restore (null = nothing changed).</summary>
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

        /// <summary>Client: own offers. Called before the page generates cards (first time per page).</summary>
        internal static void Reseed(App_PerkPage page)
        {
            if (!Net.IsClient || page == null || !_reseeded.Add(page.GetInstanceID())) return;
            var pc = ComputerOf(page);
            int seed = pc != null ? unchecked((int)pc.rng.inc) : Environment.TickCount;
            // App_PerkPage.rng is the game's PcgRandom struct (state 0 = seeded from inc on first Next()).
            PageRng(page) = new PcgRandom { inc = (uint)unchecked(seed * 31 + 7919 * (Net.LocalPeer + 1)) };
            Reseeded++;
        }

        /// <summary>Replaces CL_GameManager.SetGameFlag inside App_PerkPage.PurchaseSelected: a perk pick is local.</summary>
        public static void LocalSetGameFlag(string name, bool state, string data, bool save, bool presession)
        {
            if (!Net.Active) { CL_GameManager.SetGameFlag(name, state, data, save, presession); return; }
            LocalFlags++;
            using (Net.Suppress()) CL_GameManager.SetGameFlag(name, state, data, false, presession);
        }

        public static string Describe() => $"perkComputers localFlags={LocalFlags} reseeded={Reseeded}";
    }

    // ======================= patches =======================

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

    /// <summary>Per-player key around the other App_PerkPage methods that read/write the computer flags.</summary>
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

    /// <summary>The injector shows "used" at Start only for this player's own pick.</summary>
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
                    ins.opcode = OpCodes.Call;     // same signature, static: labels/blocks stay on the instruction
                    ins.operand = LocalFlag;
                }
                yield return ins;
            }
            if (n != 1) throw new InvalidOperationException($"App_PerkPage.PurchaseSelected: expected 1 SetGameFlag call, found {n}");
        }
    }
}
