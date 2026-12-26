using System;
using ClimbTogether.Networking;

namespace ClimbTogether.Game.Interact
{
    internal static class SharedGrenades
    {
        private const float DetonateWindow = 1f;

        internal static bool Detonate(NetItem ni)
        {
            var item = ni != null && ni.ItemObject != null ? ni.ItemObject.itemData : null;
            if (item == null || item.hasBeenDestroyed || item.inventory != null || item.executionModules == null) return false;
            foreach (var module in item.executionModules)
            {
                if (!(module is ItemExecutionModule_Grenade grenade) || !grenade.active || grenade.timer > DetonateWindow) continue;
                if (!GrenadeThrowers.FirstBurst(ni.Id)) return false;
                Replicator.Unregister(ni);
                using (Net.Suppress())
                {
                    grenade.timer = 0f;
                    try { grenade.Execute(); }
                    catch (Exception e) { CtLog.Warn("[Items] detonate: " + e.Message); }
                }
                return item.hasBeenDestroyed;
            }
            return false;
        }
    }
}
