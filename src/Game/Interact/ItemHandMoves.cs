using System;
using ClimbTogether.Networking;
using HarmonyLib;

namespace ClimbTogether.Game.Interact
{
    [HarmonyPatch(typeof(Inventory), "SwapHands")]
    internal static class Patch_Inventory_SwapHands
    {
        private static void Prefix(out bool __state)
        {
            __state = Net.Active;
            if (__state) Items.LocalHandMoveDepth++;
        }

        private static Exception Finalizer(Exception __exception, bool __state)
        {
            if (__state && Items.LocalHandMoveDepth > 0) Items.LocalHandMoveDepth--;
            return __exception;
        }
    }
}
