using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    internal static class BoxCorners
    {
        public static Vector3 Offset(Vector3 e, int i) =>
            new Vector3((i & 1) != 0 ? e.x : -e.x, (i & 2) != 0 ? e.y : -e.y, (i & 4) != 0 ? e.z : -e.z);

        public static Bounds World(Transform t, Vector3 center, Vector3 half)
        {
            var b = new Bounds(t.TransformPoint(center), Vector3.zero);
            for (int i = 0; i < 8; i++) b.Encapsulate(t.TransformPoint(center + Offset(half, i)));
            return b;
        }

        public static Bounds MeshLocal(Transform root, float maxRadius, float fallbackSize, float expand)
        {
            bool any = false; var b = new Bounds(Vector3.zero, Vector3.zero);
            foreach (var mf in root.GetComponentsInChildren<MeshFilter>(true))
            {
                if (mf == null || mf.sharedMesh == null || mf.GetComponent<MeshRenderer>() == null) continue;
                var mb = mf.sharedMesh.bounds;
                for (int i = 0; i < 8; i++)
                {
                    var p = root.InverseTransformPoint(mf.transform.TransformPoint(mb.center + Offset(mb.extents, i)));
                    if (p.sqrMagnitude > maxRadius * maxRadius) continue;
                    if (!any) { b = new Bounds(p, Vector3.zero); any = true; } else b.Encapsulate(p);
                }
            }
            if (!any) b = new Bounds(Vector3.zero, Vector3.one * fallbackSize);
            b.Expand(expand);
            return b;
        }
    }
}
