using System.Collections.Generic;
using UnityEngine;

namespace ClimbTogether.Networking
{
    public static class LevelSpace
    {
        private static readonly Dictionary<ushort, Transform> _levels = new Dictionary<ushort, Transform>();
        private static readonly Dictionary<Transform, ushort> _ids = new Dictionary<Transform, ushort>();

        public static IReadOnlyDictionary<ushort, Transform> Levels => _levels;

        public const ushort NoLevel = 0;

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

        public static System.Func<Vector3, ushort> Locate = _ => NoLevel;

        public static System.Func<Vector3> WorldOffset = () => Vector3.zero;

        public static ushort ToLocal(Vector3 world, out Vector3 local)
        {
            ushort id = Locate(world);
            if (id != NoLevel && TryGetLevel(id, out var t)) { local = t.InverseTransformPoint(world); return id; }
            local = world - WorldOffset();
            return NoLevel;
        }

        public static Vector3 ToLocal(ushort level, Vector3 world)
        {
            if (level != NoLevel && TryGetLevel(level, out var t)) return t.InverseTransformPoint(world);
            return world - WorldOffset();
        }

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

        public static ushort LevelOf(Transform tr)
        {
            for (var p = tr; p != null; p = p.parent)
                if (_ids.TryGetValue(p, out var id)) return id;
            return NoLevel;
        }
    }
}
