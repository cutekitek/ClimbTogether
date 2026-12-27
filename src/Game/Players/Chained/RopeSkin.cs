using UnityEngine;

namespace ClimbTogether.Game.Players.Chained
{
    internal static class RopeSkin
    {
        private const string RebarRope = "Item_RebarRope_Handhold";
        private const string Segment = "Item_Rope_Segment";
        private const float RetrySeconds = 3f;

        public static Mesh Mesh { get; private set; }
        public static Material Material { get; private set; }
        private static float _nextTry;

        public static bool Ready
        {
            get
            {
                if (Mesh != null && Material != null) return true;
                if (Time.unscaledTime < _nextTry) return false;
                _nextTry = Time.unscaledTime + RetrySeconds;
                Find();
                return Mesh != null && Material != null;
            }
        }

        private static void Find()
        {
            int best = 0;
            foreach (var rope in Resources.FindObjectsOfTypeAll<ENV_Rope>())
            {
                if (rope == null || rope.meshRoot == null) continue;
                var filter = rope.meshRoot.GetComponentInChildren<MeshFilter>(true);
                var look = filter != null ? filter.GetComponent<MeshRenderer>() : null;
                if (look == null || filter.sharedMesh == null || look.sharedMaterial == null) continue;
                int rank = rope.transform.root.name == RebarRope ? 3 : filter.sharedMesh.name == Segment ? 2 : 1;
                if (rank <= best) continue;
                best = rank;
                Mesh = filter.sharedMesh;
                Material = look.sharedMaterial;
            }
            if (best > 0) CtLog.Info($"[Chained] rope skin: mesh '{Mesh.name}', material '{Material.name}'");
            else CtLog.Warn("[Chained] no rope mesh loaded yet");
        }
    }
}
