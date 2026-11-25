using ClimbTogether.Game.Players;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    /// <summary>
    /// DEN_GantryTurret.ShockPlayer (decompiled) only shocks <c>ENT_Player.GetPlayer()</c>, i.e. the host's own player.
    /// The host simulates the turret, so after the vanilla shock it applies the same shock to every living remote
    /// player within <c>shockRadius</c> through their proxy: damage and force are forwarded to the owner by
    /// RemotePlayerProxy, the knock-off (DropHang 0.8 s) through GripForward. The prefix captures canShockPlayer
    /// because the original consumes the shot (shockTime reset, events) regardless.
    /// </summary>
    [HarmonyPatch(typeof(DEN_GantryTurret), nameof(DEN_GantryTurret.ShockPlayer))]
    internal static class GantryShockPatch
    {
        public static int RemoteShocks;

        private static void Prefix(DEN_GantryTurret __instance, out bool __state) => __state = __instance.canShockPlayer;

        private static void Postfix(DEN_GantryTurret __instance, bool __state)
        {
            if (!Net.IsHost || !__state) return;
            var origin = __instance.transform.position;
            foreach (var p in PlayerRegistry.All)
            {
                if (p.IsLocal || !p.Alive) continue;
                if (!(p.Entity is RemotePlayerProxy proxy) || proxy == null) continue;
                if (Vector3.Distance(p.Position, origin) >= __instance.shockRadius) continue;
                var info = __instance.shockDamageInfo.CopyDamageInfo();
                info.sourceEntity = __instance;
                info.sourceObject = __instance.gameObject;
                info.position = origin;
                proxy.Damage(info);
                GripForward.Send(proxy, GripForward.Drop(0.8f));
                proxy.AddForce((p.Position - origin).normalized * __instance.shockForce + Vector3.up * 1.5f);
                RemoteShocks++;
                CtLog.Debug($"[Entities] gantry turret shocked remote player {p.Name}");
            }
        }
    }
}
