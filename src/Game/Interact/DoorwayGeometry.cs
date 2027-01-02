using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    internal static class DoorwayGeometry
    {
        private static readonly AccessTools.FieldRef<UT_Door, bool> Initialized = GameReflection.Ref<UT_Door, bool>("initialized");
        private static readonly AccessTools.FieldRef<UT_Door, Vector3> StartPos = GameReflection.Ref<UT_Door, Vector3>("startPos");
        private static readonly AccessTools.FieldRef<UT_Door, Quaternion> StartRot = GameReflection.Ref<UT_Door, Quaternion>("startRot");

        public static Vec3 V(Vector3 v) => new Vec3(v.x, v.y, v.z);
        public static Vector3 U(Vec3 v) => new Vector3(v.X, v.Y, v.Z);

        private sealed class Parts { public Collider[] Colliders; public MeshFilter[] Meshes; public float Until; }

        private const float PartsSeconds = 5f;
        private static readonly Dictionary<int, Parts> _parts = new Dictionary<int, Parts>();

        public static void ClearCache() => _parts.Clear();

        private static Parts PartsOf(Transform root)
        {
            int key = root.GetInstanceID();
            if (_parts.TryGetValue(key, out var p) && Time.unscaledTime < p.Until) return p;
            p = new Parts { Colliders = root.GetComponentsInChildren<Collider>(true), Until = Time.unscaledTime + PartsSeconds };
            _parts[key] = p;
            return p;
        }

        public static List<Vector3> LocalCorners(Transform root)
        {
            var pts = new List<Vector3>();
            var toLocal = root.worldToLocalMatrix;
            var parts = PartsOf(root);
            foreach (var c in parts.Colliders)
            {
                if (c == null || c.isTrigger) continue;
                Bounds b;
                switch (c)
                {
                    case BoxCollider bc: b = new Bounds(bc.center, bc.size); break;
                    case MeshCollider mc when mc.sharedMesh != null: b = mc.sharedMesh.bounds; break;
                    case SphereCollider sc: b = new Bounds(sc.center, Vector3.one * sc.radius * 2f); break;
                    case CapsuleCollider cc:
                    {
                        var s = Vector3.one * cc.radius * 2f;
                        if (cc.direction == 0) s.x = Mathf.Max(s.x, cc.height); else if (cc.direction == 1) s.y = Mathf.Max(s.y, cc.height); else s.z = Mathf.Max(s.z, cc.height);
                        b = new Bounds(cc.center, s);
                        break;
                    }
                    default: continue;
                }
                AddCorners(pts, toLocal * c.transform.localToWorldMatrix, b);
            }
            if (pts.Count == 0)
                foreach (var mf in parts.Meshes ??= root.GetComponentsInChildren<MeshFilter>(true))
                    if (mf != null && mf.sharedMesh != null) AddCorners(pts, toLocal * mf.transform.localToWorldMatrix, mf.sharedMesh.bounds);
            return pts.Count == 0 ? null : pts;
        }

        private static void AddCorners(List<Vector3> pts, Matrix4x4 m, Bounds b)
        {
            var c = b.center; var e = b.extents;
            for (int i = 0; i < 8; i++) pts.Add(m.MultiplyPoint3x4(c + BoxCorners.Offset(e, i)));
        }

        private static Matrix4x4? ClosedPose(UT_Door d)
        {
            if (Initialized == null || StartPos == null || StartRot == null || !Initialized(d)) return null;
            var t = d.transform;
            Vector3 pos; Quaternion rot;
            if (d.space == UT_Door.UseSpace.World) { pos = StartPos(d); rot = t.parent != null ? t.parent.rotation * StartRot(d) : StartRot(d); }
            else
            {
                pos = t.parent != null ? t.parent.TransformPoint(StartPos(d)) : StartPos(d);
                rot = t.parent != null ? t.parent.rotation * StartRot(d) : StartRot(d);
            }
            return Matrix4x4.TRS(pos, rot, t.lossyScale);
        }

        private static Matrix4x4 ClosedPose(CL_HoldLever hinge)
        {
            var t = hinge.transform;
            return Matrix4x4.TRS(t.position, t.parent != null ? t.parent.rotation : Quaternion.identity, t.lossyScale);
        }

        public static bool TryGet(Component door, out Doorway d)
        {
            d = default;
            if (door == null) return false;
            var t = door.transform;
            var local = LocalCorners(t);
            if (local == null) return false;
            var cur = t.localToWorldMatrix;
            var closedM = door is UT_Door ud ? ClosedPose(ud) ?? cur : door is CL_HoldLever hinge ? ClosedPose(hinge) : cur;
            var closed = new List<Vec3>(local.Count);
            var swept = new List<Vec3>(local.Count * 2);
            foreach (var p in local)
            {
                var a = closedM.MultiplyPoint3x4(p);
                var b = cur.MultiplyPoint3x4(p);
                closed.Add(V(a));
                swept.Add(V(b));
                swept.Add(V((a + b) * 0.5f));
            }
            var ax = ((Vector3)closedM.GetColumn(0)).normalized;
            var ay = ((Vector3)closedM.GetColumn(1)).normalized;
            var az = ((Vector3)closedM.GetColumn(2)).normalized;
            if (ax.sqrMagnitude < 0.5f || ay.sqrMagnitude < 0.5f || az.sqrMagnitude < 0.5f) return false;
            return DoorwayRule.Build(V(ax), V(ay), V(az), closed, swept, out d);
        }

        public static bool DoorSized(Component door, out Vector3 size)
        {
            size = Vector3.zero;
            if (door == null) return false;
            var local = LocalCorners(door.transform);
            if (local == null) return false;
            var s = door.transform.lossyScale;
            var lo = local[0]; var hi = local[0];
            foreach (var p in local) { lo = Vector3.Min(lo, p); hi = Vector3.Max(hi, p); }
            size = Vector3.Scale(hi - lo, new Vector3(Mathf.Abs(s.x), Mathf.Abs(s.y), Mathf.Abs(s.z)));
            return DoorwayRule.DoorSized(V(size * 0.5f));
        }
    }
}
