using System;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    public static class InteractScope
    {
        [ThreadStatic] private static int _mirror;

        public static bool Mirroring => _mirror > 0;
        public static int MirrorDepth => _mirror;

        public static void EnterMirror() => _mirror++;
        public static void ExitMirror() { if (_mirror > 0) _mirror--; }

        public static bool ClientWorldEffectsBlocked => Net.IsClient && (Net.Suppressed || _mirror > 0);

        [ThreadStatic] private static int _apply;

        public static bool LocalEffectsBlocked => _apply > 0;

        public static ApplyScope Apply() { _apply++; Net.Suppress(); return default; }

        public readonly struct ApplyScope : IDisposable
        {
            public void Dispose() { if (_apply > 0) _apply--; default(Net.SuppressScope).Dispose(); }
        }

        public static int LastLevelForgetFrame = -100;

        internal static void PruneDestroyed<TKey, TValue>(System.Collections.Generic.Dictionary<TKey, TValue> d) where TKey : UnityEngine.Object
        {
            if (d.Count == 0) return;
            System.Collections.Generic.List<TKey> rm = null;
            foreach (var k in d.Keys) if (k == null) (rm ?? (rm = new System.Collections.Generic.List<TKey>())).Add(k);
            if (rm != null) foreach (var k in rm) d.Remove(k);
        }

        public static bool TryGetId(Component c, out NetId id)
        {
            id = NetId.None;
            if (c == null) return false;
            var no = c.GetComponent<NetObject>();
            if (no != null && no.IsRegistered) { id = no.Id; return true; }
            return StaticIds.TryGet(c.transform, out id) && !id.IsNone;
        }

        public static T Resolve<T>(NetId id) where T : Component
        {
            if (id.IsNone) return null;
            if (Replicator.TryGet(id, out var no) && no != null)
            {
                var c = no.GetComponent<T>();
                if (c != null) return c;
            }
            if (id.IsStatic && StaticIds.TryResolve(id, out var t) && t != null) return t.GetComponent<T>();
            return null;
        }

        public static Vector3? PlayerPos(byte peer)
        {
            var p = PlayerRegistry.Get(peer);
            if (p == null || p.TargetObject == null) return null;
            return p.Position;
        }

        public static bool InRange(byte peer, Vector3 pos, float max)
        {
            var pp = PlayerPos(peer);
            if (!pp.HasValue) return peer == Net.LocalPeer;
            return (pp.Value - pos).sqrMagnitude <= max * max;
        }

        public static Transform LevelParent(ushort level)
        {
            if (level != LevelSpace.NoLevel && LevelSpace.TryGetLevel(level, out var t) && t != null)
            {
                var ml = t.GetComponent<M_Level>();
                return ml != null ? ml.GetParentRoot() : t;
            }
            try { return WorldLoader.GetCurrentLevelParentRoot(); } catch { return null; }
        }

        public static ushort LevelFor(Transform t)
        {
            ushort l = LevelSpace.LevelOf(t);
            if (l != LevelSpace.NoLevel) return l;
            return LevelSpace.Locate(t.position);
        }
    }
}
