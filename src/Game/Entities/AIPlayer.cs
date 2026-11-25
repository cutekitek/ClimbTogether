using System;
using System.Collections.Generic;
using System.Reflection;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    /// <summary>
    /// "Which player should this AI care about?" Replacement for the hard-wired single-player reads
    /// (<c>ENT_Player.GetPlayer()</c>, <c>ENT_Player.playerObject</c>, <c>CL_GameManager.gMan.localPlayer</c>) inside AI
    /// code. Called from the transpiled sites (see <see cref="AIPlayerRewriter"/>).
    ///
    /// Rules:
    /// <list type="bullet">
    /// <item>Not in a session, or this machine does not simulate the entity: vanilla (the local player).</item>
    /// <item>The entity already targets a living player (<c>AIGameEntity.target</c>): that player (keeps "distance to
    /// target" and "kill target" consistent, e.g. DEN_Hunter).</item>
    /// <item>Otherwise the nearest living player (local ENT_Player or the remote proxy GameEntity).</item>
    /// </list>
    /// Returned objects are GameEntity: the rewriter only redirects sites whose consumer needs GameEntity/Component
    /// members, so a RemotePlayerProxy is type-safe there.
    /// </summary>
    public static class AIPlayer
    {
        private static readonly Dictionary<Type, Func<object, Component>> _selfResolvers = new Dictionary<Type, Func<object, Component>>();

        /// <summary>Per-peer velocity estimate (remote players) from PlayerRegistry positions, updated by the module.</summary>
        private static readonly Dictionary<byte, (Vector3 last, Vector3 vel)> _vel = new Dictionary<byte, (Vector3, Vector3)>();

        public static GameEntity Vanilla() => ENT_Player.GetPlayer();

        /// <summary>Generic helper (instance AI code passes <c>this</c>).</summary>
        public static GameEntity Get(object self)
        {
            var vanilla = Vanilla();
            try
            {
                var p = Resolve(self);
                if (p == null || p.Entity == null) return vanilla;
                return Ensure(p.Entity);
            }
            catch (Exception e) { CtLog.Debug("AIPlayer.Get: " + e.Message); return vanilla; }
        }

        /// <summary>Replacement for <c>CL_GameManager.gMan.localPlayer</c> reads (gm kept for the vanilla path).</summary>
        public static GameEntity FromGMan(CL_GameManager gm, object self)
        {
            GameEntity vanilla = gm != null ? gm.localPlayer : null;
            try
            {
                var p = Resolve(self);
                if (p == null || p.Entity == null) return vanilla;
                return Ensure(p.Entity);
            }
            catch { return vanilla; }
        }

        /// <summary>Replacement for <c>player.cCon.velocity</c> reads (velocity lead when aiming).</summary>
        public static Vector3 VelocityOf(object self)
        {
            try
            {
                var p = Resolve(self);
                if (p != null && !p.IsLocal) return _vel.TryGetValue(p.Peer, out var v) ? v.vel : Vector3.zero;
            }
            catch { }
            var lp = ENT_Player.GetPlayer();
            return lp != null && lp.cCon != null ? lp.cCon.velocity : Vector3.zero;
        }

        /// <summary>Player the AI should use, or null for "use vanilla".</summary>
        public static NetPlayer Resolve(object self)
        {
            if (!Net.Active) return null;
            var comp = SelfComponent(self);
            var ent = comp as GameEntity ?? (comp != null ? comp.GetComponentInParent<GameEntity>() : null);
            var net = ent != null ? EntityNet.Of(ent) : null;
            if (ent != null)
            {
                if (!EntityFamilies.IsReplicated(EntityFamilies.Of(ent))) return null; // local scares, players, props: vanilla
                if (net != null ? !net.HasAuthority : !Net.IsHost) return null;
            }
            else if (!Net.IsHost) return null; // non-entity world logic (zones, egg sacks): host decides
            if (comp == null) return null;

            if (ent is AIGameEntity ai && ai.target != null)
            {
                var tp = ForTransform(ai.target);
                if (tp != null && tp.Alive && tp.Entity != null) return tp;
            }
            var n = PlayerRegistry.NearestAlive(comp.transform.position);
            return n != null && n.Entity != null ? n : null;
        }

        /// <summary>The registry entry whose TargetObject / Entity is <paramref name="t"/> (or a parent of it).</summary>
        public static NetPlayer ForTransform(Transform t)
        {
            if (t == null) return null;
            var all = PlayerRegistry.All;
            for (int i = 0; i < all.Count; i++)
            {
                var p = all[i];
                if (p.TargetObject != null && (p.TargetObject.transform == t || t.IsChildOf(p.TargetObject.transform))) return p;
                if (p.Entity != null && p.Entity.transform == t) return p;
            }
            return null;
        }

        public static NetPlayer ForEntity(GameEntity e)
        {
            if (e == null) return null;
            var all = PlayerRegistry.All;
            for (int i = 0; i < all.Count; i++)
                if (all[i].Entity == e || (all[i].TargetObject != null && all[i].TargetObject == e.gameObject)) return all[i];
            return null;
        }

        /// <summary>Peer of a player entity, 255 if the entity is not a player.</summary>
        public static byte PeerOf(GameEntity e) => ForEntity(e)?.Peer ?? NetConst.InvalidPeer;

        /// <summary>Proxies built by another workstream may skip GameEntity.Start: make sure buff reads cannot throw.</summary>
        private static GameEntity Ensure(GameEntity e)
        {
            if (e != null && e.curBuffs == null)
            {
                try { e.curBuffs = new GameEntity.EntityBuff(); e.curBuffs.Initialize(); e.curBuffs.gameEntity = e; } catch { }
            }
            return e;
        }

        /// <summary>Maps the <c>this</c> of a rewritten method to a Component (entity, zone, ...).</summary>
        public static Component SelfComponent(object self)
        {
            if (self == null) return null;
            if (self is Component c) return c;
            var t = self.GetType();
            Func<object, Component> f;
            lock (_selfResolvers)
            {
                if (!_selfResolvers.TryGetValue(t, out f)) { f = BuildResolver(t); _selfResolvers[t] = f; }
            }
            return f?.Invoke(self);
        }

        private static Func<object, Component> BuildResolver(Type t)
        {
            // Barnacle tongues: barnacleInterface.GetBarnacle()
            if (typeof(Barnacle_Tongue_Core).IsAssignableFrom(t))
            {
                var fi = AccessTools.Field(typeof(Barnacle_Tongue_Core), "barnacleInterface");
                if (fi != null)
                    return o =>
                    {
                        var bi = fi.GetValue(o);
                        if (bi == null) return null;
                        var m = AccessTools.Method(bi.GetType(), "GetBarnacle");
                        return m?.Invoke(bi, null) as Component;
                    };
            }
            // Modules / attack classes: first Component-typed field named like an owner.
            string[] names = { "denizen", "ent", "entity", "owner", "attackModule" };
            foreach (var n in names)
            {
                var fi = AccessTools.Field(t, n);
                if (fi == null) continue;
                if (typeof(Component).IsAssignableFrom(fi.FieldType)) return o => fi.GetValue(o) as Component;
                // nested module (AttackClass.attackModule.denizen)
                var inner = AccessTools.Field(fi.FieldType, "denizen");
                if (inner != null && typeof(Component).IsAssignableFrom(inner.FieldType))
                    return o => { var m = fi.GetValue(o); return m != null ? inner.GetValue(m) as Component : null; };
            }
            return null;
        }

        /// <summary>Module Update: velocity estimates for remote players.</summary>
        internal static void Tick(float dt)
        {
            if (dt <= 0f) return;
            var all = PlayerRegistry.All;
            for (int i = 0; i < all.Count; i++)
            {
                var p = all[i];
                if (p.IsLocal) continue;
                if (_vel.TryGetValue(p.Peer, out var s))
                {
                    var raw = (p.Position - s.last) / dt;
                    if (raw.sqrMagnitude > 2500f) raw = Vector3.zero; // teleport/respawn
                    _vel[p.Peer] = (p.Position, Vector3.Lerp(s.vel, raw, Mathf.Clamp01(dt * 8f)));
                }
                else _vel[p.Peer] = (p.Position, Vector3.zero);
            }
        }

        internal static void Clear() => _vel.Clear();
    }
}
