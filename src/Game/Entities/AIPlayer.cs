using System;
using System.Collections.Generic;
using System.Reflection;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    public static class AIPlayer
    {
        private static readonly Dictionary<Type, Func<object, Component>> _selfResolvers = new Dictionary<Type, Func<object, Component>>();

        private static readonly AccessTools.FieldRef<Barnacle_Tongue_Core, Barnacle_Tongue_Interface_Module_Basic> TongueInterface =
            GameReflection.Ref<Barnacle_Tongue_Core, Barnacle_Tongue_Interface_Module_Basic>("barnacleInterface");

        private static readonly Dictionary<byte, (Vector3 last, Vector3 vel)> _vel = new Dictionary<byte, (Vector3, Vector3)>();

        public static GameEntity Vanilla() => ENT_Player.GetPlayer();

        internal static bool Placed(NetPlayer p) => p != null && p.Alive && (p.IsLocal || p.TargetObject != null);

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

        public static NetPlayer Resolve(object self)
        {
            if (!Net.Active) return null;
            var comp = SelfComponent(self);
            var ent = comp as GameEntity ?? (comp != null ? comp.GetComponentInParent<GameEntity>() : null);
            var net = ent != null ? EntityNet.Of(ent) : null;
            if (ent != null)
            {
                if (!EntityFamilies.IsReplicated(EntityFamilies.Of(ent))) return null;
                if (net != null ? !net.HasAuthority : !Net.IsHost) return null;
            }
            else if (!Net.IsHost) return null;
            if (comp == null) return null;

            if (ent is AIGameEntity ai && ai.target != null)
            {
                var tp = ForTransform(ai.target);
                if (tp != null && tp.Entity != null && tp.Alive) return tp;
            }
            var n = PlayerRegistry.NearestTargetable(comp.transform.position);
            return n != null && n.Entity != null ? n : null;
        }

        public static NetPlayer ForTransform(Transform t)
        {
            if (t == null) return null;
            var all = PlayerRegistry.InRun;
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
            var all = PlayerRegistry.InRun;
            for (int i = 0; i < all.Count; i++)
                if (all[i].Entity == e || (all[i].TargetObject != null && all[i].TargetObject == e.gameObject)) return all[i];
            return null;
        }

        public static byte PeerOf(GameEntity e) => ForEntity(e)?.Peer ?? NetConst.InvalidPeer;

        private static GameEntity Ensure(GameEntity e)
        {
            if (e != null && e.curBuffs == null)
            {
                try { e.curBuffs = new GameEntity.EntityBuff(); e.curBuffs.Initialize(); e.curBuffs.gameEntity = e; } catch { }
            }
            return e;
        }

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
            if (typeof(Barnacle_Tongue_Core).IsAssignableFrom(t) && TongueInterface != null)
                return o => TongueInterface((Barnacle_Tongue_Core)o)?.GetBarnacle();
            if (typeof(System.Collections.IEnumerator).IsAssignableFrom(t))
            {
                var outer = AccessTools.Field(t, "<>4__this");
                var tick = outer != null ? AccessTools.Field(outer.FieldType, "tick") : null;
                if (tick == null) return null;
                return o => { var c = outer.GetValue(o); return c != null ? tick.GetValue(c) as Component : null; };
            }
            string[] names = { "denizen", "ent", "entity", "owner", "attackModule" };
            foreach (var n in names)
            {
                var fi = AccessTools.Field(t, n);
                if (fi == null) continue;
                if (typeof(Component).IsAssignableFrom(fi.FieldType)) return o => fi.GetValue(o) as Component;
                var inner = AccessTools.Field(fi.FieldType, "denizen");
                if (inner != null && typeof(Component).IsAssignableFrom(inner.FieldType))
                    return o => { var m = fi.GetValue(o); return m != null ? inner.GetValue(m) as Component : null; };
            }
            return null;
        }

        internal static void Tick(float dt)
        {
            if (dt <= 0f) return;
            var all = PlayerRegistry.InRun;
            for (int i = 0; i < all.Count; i++)
            {
                var p = all[i];
                if (p.IsLocal) continue;
                if (_vel.TryGetValue(p.Peer, out var s))
                {
                    var raw = (p.Position - s.last) / dt;
                    if (raw.sqrMagnitude > 2500f) raw = Vector3.zero;
                    _vel[p.Peer] = (p.Position, Vector3.Lerp(s.vel, raw, Mathf.Clamp01(dt * 8f)));
                }
                else _vel[p.Peer] = (p.Position, Vector3.zero);
            }
        }

        internal static void Clear() => _vel.Clear();
    }
}
