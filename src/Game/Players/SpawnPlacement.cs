using UnityEngine;

namespace ClimbTogether.Game.Players
{
    public static class SpawnPlacement
    {
        public const float FloorClearance = 0.4f;
        public const float DefaultFeetOffset = 1.0f;

        public static float FeetOffset(ENT_Player p = null)
        {
            p = p ?? ENT_Player.playerObject;
            var c = p != null ? p.cCon : null;
            if (c == null) return DefaultFeetOffset;
            float scale = Mathf.Abs(p.transform.lossyScale.y);
            if (scale < 0.01f) scale = 1f;
            return Mathf.Max(0.3f, (c.height * 0.5f - c.center.y) * scale);
        }

        public static float Radius(ENT_Player p = null)
        {
            p = p ?? ENT_Player.playerObject;
            var c = p != null ? p.cCon : null;
            if (c == null) return 0.3f;
            float s = Mathf.Abs(p.transform.lossyScale.x);
            return Mathf.Max(0.2f, c.radius * (s < 0.01f ? 1f : s));
        }

        public static Vector3 StandOn(Vector3 floor, ENT_Player p = null) => floor + Vector3.up * (FeetOffset(p) + FloorClearance);

        public static int WorldMask(ENT_Player p = null)
        {
            p = p ?? ENT_Player.playerObject;
            if (p == null) return Physics.DefaultRaycastLayers;
            int layer = p.gameObject.layer;
            return CollidesWith(layer) & ~(1 << layer);
        }

        public static int CollidesWith(int layer)
        {
            int mask = 0;
            for (int i = 0; i < 32; i++) if (!Physics.GetIgnoreLayerCollision(layer, i)) mask |= 1 << i;
            return mask;
        }

        public static bool Blocked(Vector3 pivot, int mask, ENT_Player p = null)
        {
            float half = FeetOffset(p), r = Radius(p);
            var bottom = pivot + Vector3.up * (-half + r + 0.05f);
            var top = pivot + Vector3.up * Mathf.Max(-half + r + 0.05f, half - r - 0.05f);
            return Physics.CheckCapsule(bottom, top, r * 0.95f, mask, QueryTriggerInteraction.Ignore);
        }

        public static bool TryStandNear(Vector3 near, out Vector3 pivot, out Vector3 floor, float above = 1.5f, float below = 4.5f, int mask = 0, ENT_Player p = null)
        {
            pivot = floor = default;
            if (mask == 0) mask = WorldMask(p);
            if (!Physics.Raycast(near + Vector3.up * above, Vector3.down, out var hit, above + below, mask, QueryTriggerInteraction.Ignore)) return false;
            if (hit.normal.y < 0.6f) return false;
            floor = hit.point;
            pivot = StandOn(floor, p);
            return !Blocked(pivot, mask, p);
        }
    }
}
