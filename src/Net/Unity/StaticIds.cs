using System.Collections.Generic;
using UnityEngine;

namespace ClimbTogether.Networking
{
    public static class StaticIds
    {
        private static readonly Dictionary<Transform, NetId> _byTransform = new Dictionary<Transform, NetId>();
        private static readonly Dictionary<NetId, Transform> _byId = new Dictionary<NetId, Transform>();
        private static readonly Dictionary<ushort, List<Transform>> _perLevel = new Dictionary<ushort, List<Transform>>();
        private static readonly Dictionary<ushort, uint> _levelHash = new Dictionary<ushort, uint>();

        public static event System.Action<ushort, Transform> LevelIndexed;
        public static event System.Action<ushort> LevelForgotten;

        public static uint IndexLevel(ushort levelInstance, Transform root)
        {
            var list = Snapshot(root, out uint h);
            return IndexLevel(levelInstance, root, list, h);
        }

        public static List<Transform> Snapshot(Transform root, out uint h)
        {
            var list = new List<Transform>(1024);
            Walk(root, list);
            if (list.Count > NetId.MaxIndex) list.RemoveRange((int)NetId.MaxIndex, list.Count - (int)NetId.MaxIndex);
            h = 2166136261;
            foreach (var t in list)
            {
                h = (h ^ (uint)t.childCount) * 16777619;
                foreach (char c in t.name) h = (h ^ c) * 16777619;
            }
            return list;
        }

        public static uint IndexLevel(ushort levelInstance, Transform root, List<Transform> list, uint h)
        {
            Forget(levelInstance);
            for (int i = 0; i < list.Count; i++)
            {
                var t = list[i];
                if (t == null) continue;
                var id = NetId.Static(levelInstance, (uint)i);
                _byTransform[t] = id; _byId[id] = t;
            }
            _perLevel[levelInstance] = list;
            _levelHash[levelInstance] = h;
            try { LevelIndexed?.Invoke(levelInstance, root); } catch (System.Exception e) { CtLog.Error("StaticIds.LevelIndexed handler", e); }
            return h;
        }

        private static void Walk(Transform t, List<Transform> list)
        {
            list.Add(t);
            for (int i = 0; i < t.childCount; i++) Walk(t.GetChild(i), list);
        }

        public static void Forget(ushort levelInstance)
        {
            if (!_perLevel.TryGetValue(levelInstance, out var list)) return;
            try { LevelForgotten?.Invoke(levelInstance); } catch (System.Exception e) { CtLog.Error("StaticIds.LevelForgotten handler", e); }
            for (int i = 0; i < list.Count; i++)
            {
                if (!ReferenceEquals(list[i], null)) _byTransform.Remove(list[i]);
                _byId.Remove(NetId.Static(levelInstance, (uint)i));
            }
            _perLevel.Remove(levelInstance);
            _levelHash.Remove(levelInstance);
        }

        public static bool TryGet(Transform t, out NetId id) { id = NetId.None; return t != null && _byTransform.TryGetValue(t, out id); }
        public static bool TryGet(Component c, out NetId id) { id = NetId.None; return c != null && TryGet(c.transform, out id); }
        public static bool TryResolve(NetId id, out Transform t) => _byId.TryGetValue(id, out t) && t != null;
        public static bool IsIndexed(ushort levelInstance) => _perLevel.ContainsKey(levelInstance);
        public static bool TryGetHash(ushort levelInstance, out uint hash) => _levelHash.TryGetValue(levelInstance, out hash);
    }

    public static class SpawnRouting
    {
        public delegate bool Handler(GameObject spawned);
        private static readonly List<(int order, Handler h)> _handlers = new List<(int, Handler)>();

        public static void Register(int order, Handler handler)
        {
            _handlers.Add((order, handler));
            _handlers.Sort((a, b) => a.order.CompareTo(b.order));
        }

        public static bool Announce(GameObject spawned)
        {
            if (spawned == null || !Net.IsHost || !NetScene.IsGameplay) return false;
            foreach (var (_, h) in _handlers)
            {
                try { if (h(spawned)) return true; }
                catch (System.Exception e) { CtLog.Error("SpawnRouting handler", e); }
            }
            CtLog.Debug("SpawnRouting: nobody replicates " + spawned.name);
            return false;
        }
    }
}
