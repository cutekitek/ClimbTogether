using System.Collections.Generic;
using ClimbTogether.Game.Players;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    public sealed class GrappleTether : MonoBehaviour
    {
        public byte Peer;

        private static readonly Dictionary<string, bool> _isGrappleGun = new Dictionary<string, bool>();
        public static int Tethered;

        private Projectile_Grapple _p;
        private bool _counted;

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
            if (_p == null || !RemotePlayers.All.TryGetValue(Peer, out var rp)) return;
            var hands = rp.Avatar?.Hands;
            if (hands == null) return;
            for (int i = 0; i < hands.Length && i < 2; i++)
            {
                if (!IsGrappleGun(rp.Held[i].Prefab) || hands[i] == null || !hands[i].Shown || hands[i].Root == null) continue;
                _p.ScaleTetherTo(hands[i].Root.transform.position);
                if (!_counted) { _counted = true; Tethered++; }
                return;
            }
        }
    }
}
