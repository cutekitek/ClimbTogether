using System.Collections.Generic;
using UnityEngine;

namespace ClimbTogether.Networking
{
    /// <summary>
    /// Level-local coordinates. The game uses a floating origin (CL_GameManager.SetWorldOffset shifts the world
    /// independently on each client) and levels may be flipped (localScale.x = -1), so world positions are never
    /// sent on the wire. Instead: (levelInstanceId, position local to that level's transform).
    ///
    /// The World module registers every level instance as it is created (host-assigned ids) and unregisters it
    /// when destroyed. Everything else only uses the conversion helpers.
    /// </summary>
    public static class LevelSpace
    {
        private static readonly Dictionary<ushort, Transform> _levels = new Dictionary<ushort, Transform>();
        private static readonly Dictionary<Transform, ushort> _ids = new Dictionary<Transform, ushort>();

        public static IReadOnlyDictionary<ushort, Transform> Levels => _levels;

        /// <summary>Level used when a position is not inside any registered level (start room etc.).</summary>
        public const ushort NoLevel = 0;

        /// <summary>Called by the World module. <paramref name="levelRoot"/> is the M_Level transform.</summary>
        public static void Register(ushort levelInstanceId, Transform levelRoot)
        {
            if (levelRoot == null) return;
            if (_levels.TryGetValue(levelInstanceId, out var old) && old != null) _ids.Remove(old);
            _levels[levelInstanceId] = levelRoot;
            _ids[levelRoot] = levelInstanceId;
        }

        public static void Unregister(ushort levelInstanceId)
        {
            if (_levels.TryGetValue(levelInstanceId, out var t)) { if (t != null) _ids.Remove(t); _levels.Remove(levelInstanceId); }
        }

        public static void Clear() { _levels.Clear(); _ids.Clear(); }

        public static bool TryGetLevel(ushort id, out Transform t) => _levels.TryGetValue(id, out t) && t != null;
        public static bool TryGetId(Transform levelRoot, out ushort id) => _ids.TryGetValue(levelRoot, out id);

        /// <summary>
        /// Delegate set by the World module: finds the level instance containing a world position
        /// (normally via WorldLoader.GetClosestLevelToPosition). Returns NoLevel when unknown.
        /// </summary>
        public static System.Func<Vector3, ushort> Locate = _ => NoLevel;

        /// <summary>
        /// Delegate set by the World module: world-space origin offset for NoLevel positions so they survive
        /// floating-origin shifts (world = local + offset). Defaults to zero.
        /// </summary>
        public static System.Func<Vector3> WorldOffset = () => Vector3.zero;

        /// <summary>Convert a world position to (level, local). Falls back to NoLevel + offset-corrected world.</summary>
        public static ushort ToLocal(Vector3 world, out Vector3 local)
        {
            ushort id = Locate(world);
            if (id != NoLevel && TryGetLevel(id, out var t)) { local = t.InverseTransformPoint(world); return id; }
            local = world - WorldOffset();
            return NoLevel;
        }

        /// <summary>Convert to local using a known level (e.g. the level an entity is parented to).</summary>
        public static Vector3 ToLocal(ushort level, Vector3 world)
        {
            if (level != NoLevel && TryGetLevel(level, out var t)) return t.InverseTransformPoint(world);
            return world - WorldOffset();
        }

        /// <summary>False if the level is not loaded on this machine (caller should hide/queue the object).</summary>
        public static bool TryToWorld(ushort level, Vector3 local, out Vector3 world)
        {
            if (level == NoLevel) { world = local + WorldOffset(); return true; }
            if (TryGetLevel(level, out var t)) { world = t.TransformPoint(local); return true; }
            world = local; return false;
        }

        public static Quaternion RotToLocal(ushort level, Quaternion world)
            => level != NoLevel && TryGetLevel(level, out var t) ? Quaternion.Inverse(t.rotation) * world : world;

        public static Quaternion RotToWorld(ushort level, Quaternion local)
            => level != NoLevel && TryGetLevel(level, out var t) ? t.rotation * local : local;

        /// <summary>Finds the registered level an object lives under (walks parents). NoLevel if none.</summary>
        public static ushort LevelOf(Transform tr)
        {
            for (var p = tr; p != null; p = p.parent)
                if (_ids.TryGetValue(p, out var id)) return id;
            return NoLevel;
        }
    }
}
