using System;
using System.Collections.Generic;
using ClimbTogether.Game.Players;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    /// <summary>
    /// Contact attacks against remote players.
    /// <para>Charge / ram attacks hit in a collision callback on the attacker's rigidbody:
    /// <c>DenizenAttackModule_Basic.OnCollisionEnter</c> (Denizen_Drone_Core, Pulser and every modular charger),
    /// <c>DEN_BasicFlier.OnCollisionEnter</c> (melee dive), <c>DEN_Drone</c> / <c>DEN_Bloodbug.OnCollisionEnter</c>. The
    /// local player is hit through its CharacterController / physics capsule. A <see cref="RemotePlayerProxy"/> only has
    /// a TRIGGER capsule (so AI overlap and sight queries find it without it blocking anything), and a trigger never
    /// produces OnCollisionEnter: the host's drones flew through clients and never damaged them (Core play test).</para>
    /// <para>Fix: every proxy also gets a solid capsule that can only touch denizen layers
    /// (<c>includeLayers</c> = layers of the replicated entities' colliders, <c>excludeLayers</c> = everything else), so a
    /// charging denizen bumps into the remote player exactly like into the local one and the vanilla hit code runs on the
    /// proxy (damage and push are forwarded by the proxy, knock-off / grip damage by <see cref="GripForward"/>). Props,
    /// the world, the local player and level triggers are unaffected (no Rigidbody on the proxy, nothing else included).</para>
    /// </summary>
    internal static class ProxyContact
    {
        private sealed class Body : MonoBehaviour { public CapsuleCollider Solid; public CapsuleCollider Source; public float NextCheck; }

        private static int _entityMask;
        private static int _playerLayers = -1;
        private static float _nextScan;
        public static int Bodies;

        internal static int EntityMask => _entityMask;

        /// <summary>Module Update: keep the mask and the proxies' contact capsules current.</summary>
        internal static void Tick()
        {
            if (!Net.Active) return;
            if (Time.unscaledTime >= _nextScan)
            {
                _nextScan = Time.unscaledTime + 2f;
                ScanLayers();
            }
            if (_entityMask == 0) return;
            var all = PlayerRegistry.All;
            for (int i = 0; i < all.Count; i++)
            {
                if (!(all[i].Entity is RemotePlayerProxy proxy) || proxy == null) continue;
                try { Ensure(proxy); } catch (Exception e) { CtLog.Debug("[Entities] proxy contact: " + e.Message); }
            }
        }

        private static void ScanLayers()
        {
            if (_playerLayers < 0)
            {
                _playerLayers = 0;
                foreach (var n in new[] { "Player", "Player Physics", "Inventory", "Ignore Raycast", "UI" })
                {
                    int l = LayerMask.NameToLayer(n);
                    if (l >= 0) _playerLayers |= 1 << l;
                }
            }
            int mask = _entityMask;
            foreach (var net in EntityNet.All)
            {
                if (net == null || net.Entity == null || net.Entity.dead) continue;
                foreach (var c in net.Entity.GetComponents<Collider>())
                    if (c != null && !c.isTrigger) mask |= 1 << c.gameObject.layer;
            }
            mask &= ~_playerLayers;
            if (mask != _entityMask)
            {
                _entityMask = mask;
                CtLog.Debug($"[Entities] proxy contact layers: {Describe(mask)}");
                foreach (var b in UnityEngine.Object.FindObjectsByType<Body>(FindObjectsSortMode.None)) Apply(b);
            }
        }

        private static void Ensure(RemotePlayerProxy proxy)
        {
            var b = proxy.GetComponent<Body>();
            if (b != null && b.Solid != null) { Follow(b); return; }
            CapsuleCollider src = null;
            foreach (var c in proxy.GetComponents<CapsuleCollider>()) if (c != null) { src = c; break; }
            if (src == null) return;
            if (!src.isTrigger) return; // queriesHitTriggers off: the proxy capsule is already solid
            b = proxy.gameObject.AddComponent<Body>();
            b.Source = src;
            b.Solid = proxy.gameObject.AddComponent<CapsuleCollider>();
            b.Solid.isTrigger = false;
            Follow(b);
            Apply(b);
            var local = ENT_Player.GetPlayer();
            if (local != null)
                foreach (var c in local.GetComponentsInChildren<Collider>(true))
                    if (c != null) Physics.IgnoreCollision(b.Solid, c, true);
            Bodies++;
            CtLog.Info($"[Entities] contact capsule on {proxy.name} (denizen layers {Describe(_entityMask)})");
        }

        private static void Follow(Body b)
        {
            if (b.Source == null || b.Solid == null) return;
            b.Solid.height = b.Source.height; b.Solid.radius = b.Source.radius; b.Solid.center = b.Source.center; b.Solid.direction = b.Source.direction;
            if (Time.time < b.NextCheck) return;
            b.NextCheck = Time.time + 0.2f;
            // Only while a denizen simulated here is close: a dead / spectating teammate is not in the world, and loose
            // props sharing a denizen layer (Interactable) are not pushed around by a remote player standing still.
            var p = AIPlayer.ForEntity(b.GetComponent<GameEntity>());
            bool on = (p == null || p.Alive) && DenizenNear(b.transform.position, NearRadius);
            if (b.Solid.enabled != on) b.Solid.enabled = on;
        }

        public const float NearRadius = 10f;

        private static bool DenizenNear(Vector3 pos, float r)
        {
            float r2 = r * r;
            foreach (var net in EntityNet.All)
            {
                if (net == null || net.AI == null || net.Entity.dead || !net.HasAuthority) continue;
                if ((net.Entity.transform.position - pos).sqrMagnitude < r2) return true;
            }
            return false;
        }

        private static void Apply(Body b)
        {
            if (b == null || b.Solid == null) return;
            b.Solid.includeLayers = _entityMask;
            b.Solid.excludeLayers = ~_entityMask;
        }

        private static string Describe(int mask)
        {
            var names = new List<string>();
            for (int i = 0; i < 32; i++) if ((mask & (1 << i)) != 0) names.Add(LayerMask.LayerToName(i));
            return string.Join(",", names);
        }

        internal static void Clear() { _entityMask = 0; _nextScan = 0f; }
    }
}
