using System.Collections.Generic;
using ClimbTogether.Game.Interact;
using UnityEngine;

namespace ClimbTogether.Game.Players.Chained
{
    internal static class RopeSolids
    {
        private static readonly Dictionary<int, bool> _static = new Dictionary<int, bool>();
        private static readonly RaycastHit[] _hits = new RaycastHit[32];
        private static int _mask;
        private static ENT_Player _maskFor;
        private static Transform _besides;
        private static readonly Dictionary<int, UT_Door> _doors = new Dictionary<int, UT_Door>();

        public static int Casts, Ignored;

        public static void Reset()
        {
            _static.Clear();
            _doors.Clear();
            _maskFor = null;
        }

        private static int Mask()
        {
            var p = ENT_Player.playerObject;
            if (p != null && p != _maskFor) { _maskFor = p; _mask = SpawnPlacement.WorldMask(p); }
            return _mask;
        }

        public static bool Blocks(Collider c)
        {
            if (_besides != null && c.transform.IsChildOf(_besides)) return false;
            int id = c.GetInstanceID();
            if (_doors.TryGetValue(id, out var door)) return _besides == null && DoorPinch.IsShut(door);
            if (_static.TryGetValue(id, out bool solid)) return solid;
            if (_static.Count > 8192) _static.Clear();
            door = c.GetComponentInParent<UT_Door>();
            if (door != null && c.GetComponentInParent<GameEntity>() == null && DoorwayGeometry.DoorSized(door, out _))
            {
                if (_doors.Count > 1024) _doors.Clear();
                _doors[id] = door;
                return _besides == null && DoorPinch.IsShut(door);
            }
            solid = c.attachedRigidbody == null
                    && c.GetComponentInParent<GameEntity>() == null
                    && door == null
                    && c.GetComponentInParent<RemotePlayerProxy>() == null
                    && c.GetComponentInParent<PlayerGrabBody>() == null;
            _static[id] = solid;
            return solid;
        }

        public static bool Hit(Vector3 from, Vector3 to, out RaycastHit hit)
        {
            Casts++;
            int mask = Mask();
            if (!Physics.Linecast(from, to, out hit, mask, QueryTriggerInteraction.Ignore)) return false;
            if (Blocks(hit.collider)) return true;
            Ignored++;
            Vector3 d = to - from;
            float len = d.magnitude;
            int n = Physics.RaycastNonAlloc(from, d / len, _hits, len, mask, QueryTriggerInteraction.Ignore);
            float best = float.MaxValue;
            for (int i = 0; i < n; i++)
            {
                if (_hits[i].distance >= best || !Blocks(_hits[i].collider)) continue;
                best = _hits[i].distance;
                hit = _hits[i];
            }
            return best < float.MaxValue;
        }

        public static bool Clear(Vector3 a, Vector3 b) => !Hit(a, b, out _);

        public static bool ClearBesides(Vector3 a, Vector3 b, Transform door)
        {
            _besides = door;
            try { return ClearBothWays(a, b); }
            finally { _besides = null; }
        }

        public static bool ClearBothWays(Vector3 a, Vector3 b) => Clear(a, b) && Clear(b, a);
    }
}
