using System.Collections.Generic;
using UnityEngine;

namespace ClimbTogether.Networking
{
    /// <summary>
    /// Deterministic ids for objects that are part of a level prefab (handholds, props, machines, buttons, placed
    /// denizens...). The World module calls <see cref="IndexLevel"/> once per level instance, at a point where the
    /// level hierarchy is identical on every machine (after generation + HandholdManager.LoadHandholds, before
    /// gameplay can reparent/destroy anything). The walk is depth-first over ALL children (active or not) in sibling
    /// order; each Transform gets the next index. Other modules then look up ids by Transform.
    /// Objects created later at runtime are NOT indexed: they must use dynamic ids (NetSpawner).
    /// </summary>
    public static class StaticIds
    {
        private static readonly Dictionary<Transform, NetId> _byTransform = new Dictionary<Transform, NetId>();
        private static readonly Dictionary<NetId, Transform> _byId = new Dictionary<NetId, Transform>();
        private static readonly Dictionary<ushort, List<Transform>> _perLevel = new Dictionary<ushort, List<Transform>>();
        private static readonly Dictionary<ushort, uint> _levelHash = new Dictionary<ushort, uint>();

        /// <summary>Raised after a level was indexed (modules attach their NetObjects to static objects here).</summary>
        public static event System.Action<ushort, Transform> LevelIndexed;
        /// <summary>Raised before a level's ids are dropped (level destroyed).</summary>
        public static event System.Action<ushort> LevelForgotten;

        /// <summary>Index a level hierarchy. Returns a structure hash (count + names) to verify against the host.</summary>
        public static uint IndexLevel(ushort levelInstance, Transform root)
        {
            Forget(levelInstance);
            var list = new List<Transform>(1024);
            Walk(root, list);
            uint h = 2166136261;
            for (int i = 0; i < list.Count && i < NetId.MaxIndex; i++)
            {
                var t = list[i];
                var id = NetId.Static(levelInstance, (uint)i);
                _byTransform[t] = id; _byId[id] = t;
                h = (h ^ (uint)t.childCount) * 16777619;
                foreach (char c in t.name) h = (h ^ c) * 16777619;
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
                if (list[i] != null) _byTransform.Remove(list[i]);
                _byId.Remove(NetId.Static(levelInstance, (uint)i));
            }
            _perLevel.Remove(levelInstance);
            _levelHash.Remove(levelInstance);
        }

        public static void Clear() { _byTransform.Clear(); _byId.Clear(); _perLevel.Clear(); _levelHash.Clear(); }

        public static bool TryGet(Transform t, out NetId id) { id = NetId.None; return t != null && _byTransform.TryGetValue(t, out id); }
        public static bool TryGet(Component c, out NetId id) { id = NetId.None; return c != null && TryGet(c.transform, out id); }
        public static bool TryResolve(NetId id, out Transform t) => _byId.TryGetValue(id, out t) && t != null;
        public static bool IsIndexed(ushort levelInstance) => _perLevel.ContainsKey(levelInstance);
        public static bool TryGetHash(ushort levelInstance, out uint hash) => _levelHash.TryGetValue(levelInstance, out hash);
    }

    /// <summary>
    /// Routes "the game just spawned this object at runtime" to whichever module replicates that kind of object.
    /// Spawner patches (host side) call <see cref="Announce"/>; modules register a handler that returns true if it
    /// took ownership (e.g. Entities for GameEntity, Interact for Item_Object/CL_Prop).
    /// </summary>
    public static class SpawnRouting
    {
        public delegate bool Handler(GameObject spawned);
        private static readonly List<(int order, Handler h)> _handlers = new List<(int, Handler)>();

        /// <summary>Lower order is asked first (more specific handlers first).</summary>
        public static void Register(int order, Handler handler)
        {
            _handlers.Add((order, handler));
            _handlers.Sort((a, b) => a.order.CompareTo(b.order));
        }

        /// <summary>Host: announce a runtime spawn. Returns true if some module replicated it.</summary>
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
