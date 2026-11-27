using System;
using ClimbTogether.Networking;
using HarmonyLib;

namespace ClimbTogether.Game.Interact
{
    /// <summary>
    /// Inventory.SwapHands ("Hand-Swap" key, i.e. moving an item to the other / off hand) is implemented by vanilla as
    /// DropItemFromHand(Vector3.zero, h) — which, with the inventory closed, calls DropItemIntoWorld(item, Vector3.zero) —
    /// followed by AddItemToHand on the other hand, all in the same frame. Without this marker the world-drop postfix
    /// announced a new world item at the world origin and the following AddItemToHand was treated as a world pickup:
    /// on a client that sent an ItemPickupRequest for an object the host saw far away at the origin (or had not
    /// spawned yet), the host denied it and the client's undo removed the item from its hand (destroyed it, or put it
    /// back "into the world" at the origin) — the item vanished. On the host the same path spawned and despawned a
    /// ghost copy on every client. While the swap runs, Items' drop/pickup hooks treat it as a purely local move.
    /// </summary>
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
