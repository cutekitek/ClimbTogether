using System.Collections.Generic;
using ClimbTogether.Game.Players;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    public sealed class GrappleTether : MonoBehaviour
    {
        public byte Peer;
        public bool Tethered = true;

        private static readonly HarmonyLib.AccessTools.FieldRef<HandItem_Shoot_Grapple, Projectile_Grapple> GunProjectile =
            HarmonyLib.AccessTools.FieldRefAccess<HandItem_Shoot_Grapple, Projectile_Grapple>("grappleProjectile");

        private static readonly Dictionary<string, bool> _isGrappleGun = new Dictionary<string, bool>();
        public static int TetherCount;

        private Projectile_Grapple _p;
        private bool _counted, _drawn;

        internal static void KeepAlive(Projectile p)
        {
            if (!(p is Projectile_Grapple g) || g.GetComponent<GrappleTether>() == null) return;
            g.destroyOnHit = false;
            g.SetLifetime(float.PositiveInfinity);
        }

        internal static void Attach(Projectile_Grapple p, byte peer)
        {
            var t = p.gameObject.AddComponent<GrappleTether>();
            t.Peer = peer;
            t._p = p;
        }

        internal static bool HeldByLocalGun(Component streamer)
        {
            var p = streamer != null ? streamer.GetComponent<Projectile_Grapple>() : null;
            var lp = ENT_Player.GetPlayer();
            if (p == null || lp == null || lp.hands == null) return false;
            foreach (var h in lp.hands)
            {
                var gun = h?.GetHandItem() as HandItem_Shoot_Grapple;
                if (gun != null && gun.isActiveAndEnabled && GunProjectile(gun) == p) return true;
            }
            return false;
        }

        private static bool IsGrappleGun(string prefab)
        {
            if (string.IsNullOrEmpty(prefab)) return false;
            if (_isGrappleGun.TryGetValue(prefab, out bool v)) return v;
            try
            {
                var io = CL_AssetManager.GetItemObjectPrefab(prefab);
                v = io != null && io.itemData != null && io.itemData.handItemAsset is HandItem_Shoot_Grapple;
            }
            catch { v = false; }
            _isGrappleGun[prefab] = v;
            return v;
        }

        private void Update()
        {
            if (_p == null) return;
            if (Tethered && RemotePlayers.All.TryGetValue(Peer, out var rp) && rp.Avatar != null && rp.Avatar.Visible)
            {
                var hands = rp.Avatar.Hands;
                for (int i = 0; i < 2; i++)
                {
                    if (!IsGrappleGun(rp.Held[i].Prefab)) continue;
                    var h = hands != null && i < hands.Length ? hands[i] : null;
                    Vector3 at = h != null && h.Shown && h.Root != null ? h.Root.transform.position : rp.Avatar.HandPoint(i);
                    _p.ScaleTetherTo(at);
                    _drawn = true;
                    if (!_counted) { _counted = true; TetherCount++; }
                    return;
                }
            }
            if (!_drawn) return;
            _drawn = false;
            if (_p.hookMesh != null) _p.hookMesh.gameObject.SetActive(false);
        }
    }
}
