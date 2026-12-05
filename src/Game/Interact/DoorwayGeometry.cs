using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    /// <summary>
    /// The doorway of a door component as a <see cref="Doorway"/> (Net/Pure/DoorwayRule.cs):
    /// <list type="bullet">
    /// <item>The panel: the corners of every non-trigger collider under the door object (box, mesh, sphere, capsule),
    /// or of its meshes when it has no collider, in the door object's own frame. A UT_Door moves its own transform, so
    /// these points ride with it.</item>
    /// <item>UT_Door: the closed pose is the pose Initialize() captured (private startPos / startRot, in the door's
    /// <c>space</c>); the doorway is the panel at the closed pose plus the panel at the current pose and midway (the
    /// sweep), in the closed pose's frame. Before Initialize() the current pose is the closed one.</item>
    /// <item>Animator doors (HabBlue bulkheads, sewer doors): no pose is known, the whole object (frame and panels) is the
    /// doorway, in the animated object's frame.</item>
    /// </list>
    /// </summary>
    internal static class DoorwayGeometry
    {
        private static readonly AccessTools.FieldRef<UT_Door, bool> Initialized = Ref<bool>("initialized");
        private static readonly AccessTools.FieldRef<UT_Door, Vector3> StartPos = Ref<Vector3>("startPos");
        private static readonly AccessTools.FieldRef<UT_Door, Quaternion> StartRot = Ref<Quaternion>("startRot");

        private static AccessTools.FieldRef<UT_Door, T> Ref<T>(string name)
        {
            try { return AccessTools.FieldRefAccess<UT_Door, T>(name); }
            catch (Exception e) { CtLog.Warn($"[DoorSwitch] UT_Door.{name}: {e.Message}"); return null; }
        }

        public static Vec3 V(Vector3 v) => new Vec3(v.x, v.y, v.z);
        public static Vector3 U(Vec3 v) => new Vector3(v.X, v.Y, v.Z);

        /// <summary>Panel corners in the door object's local space (null when it has no geometry).</summary>
        public static List<Vector3> LocalCorners(Transform root)
        {
            var pts = new List<Vector3>();
            var toLocal = root.worldToLocalMatrix;
            foreach (var c in root.GetComponentsInChildren<Collider>(true))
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
                foreach (var mf in root.GetComponentsInChildren<MeshFilter>(true))
                    if (mf != null && mf.sharedMesh != null) AddCorners(pts, toLocal * mf.transform.localToWorldMatrix, mf.sharedMesh.bounds);
            return pts.Count == 0 ? null : pts;
        }

        private static void AddCorners(List<Vector3> pts, Matrix4x4 m, Bounds b)
        {
            var c = b.center; var e = b.extents;
            for (int i = 0; i < 8; i++)
                pts.Add(m.MultiplyPoint3x4(c + new Vector3((i & 1) != 0 ? e.x : -e.x, (i & 2) != 0 ? e.y : -e.y, (i & 4) != 0 ? e.z : -e.z)));
        }

        /// <summary>World matrix of a UT_Door at its closed pose (lerp 0); null = the current pose is the closed one.</summary>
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

        /// <summary>The doorway of a closing target; false when it has no geometry or is not door-sized.</summary>
        public static bool TryGet(Component door, out Doorway d)
        {
            d = default;
            if (door == null) return false;
            var t = door.transform;
            var local = LocalCorners(t);
            if (local == null) return false;
            var cur = t.localToWorldMatrix;
            var closedM = door is UT_Door ud ? ClosedPose(ud) ?? cur : cur;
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

        /// <summary>Is the closed panel big enough to pass (prefabs too: uses only local geometry)?</summary>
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
