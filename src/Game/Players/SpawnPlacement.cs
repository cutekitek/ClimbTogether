using UnityEngine;

namespace ClimbTogether.Game.Players
{
    /// <summary>
    /// Where to put the local player's body so it stands on a floor instead of in it. Shared by admin respawns /
    /// teleports (<see cref="AdminMoves"/>, console <c>ct_respawn</c>, <c>ct_tp</c>) and breakroom respawns
    /// (<see cref="Breakrooms.SpawnPoint"/>); any new respawn source (e.g. a break-room computer button) should go through
    /// <see cref="StandOn"/> / <see cref="TryStandNear"/> as well.
    /// <para>ENT_Player's pivot (transform.position, what Teleport sets) is the middle of its CharacterController capsule
    /// (cCon.center ≈ 0 standing), not its feet. The admin spot used to be "floor hit + 0.1 m", which put the capsule
    /// centre 0.1 m above the floor and its bottom ~0.8 m under it: the player fell through the floor.</para>
    /// </summary>
    public static class SpawnPlacement
    {
        /// <summary>Gap between the capsule bottom and the floor after a placement (m): the body drops onto it.</summary>
        public const float FloorClearance = 0.4f;
        /// <summary>Used while no local player exists (half of the standing capsule, measured: see STATUS).</summary>
        public const float DefaultFeetOffset = 1.0f;

        /// <summary>Distance from the player's pivot down to the bottom of its capsule (scaled), standing or crouched.</summary>
        public static float FeetOffset(ENT_Player p = null)
        {
            p = p ?? ENT_Player.playerObject;
            var c = p != null ? p.cCon : null;
            if (c == null) return DefaultFeetOffset;
            float scale = Mathf.Abs(p.transform.lossyScale.y);
            if (scale < 0.01f) scale = 1f;
            return Mathf.Max(0.3f, (c.height * 0.5f - c.center.y) * scale);
        }

        /// <summary>Capsule radius (scaled) of the local player.</summary>
        public static float Radius(ENT_Player p = null)
        {
            p = p ?? ENT_Player.playerObject;
            var c = p != null ? p.cCon : null;
            if (c == null) return 0.3f;
            float s = Mathf.Abs(p.transform.lossyScale.x);
            return Mathf.Max(0.2f, c.radius * (s < 0.01f ? 1f : s));
        }

        /// <summary>The pivot position that puts the capsule bottom <see cref="FloorClearance"/> m above <paramref name="floor"/>.</summary>
        public static Vector3 StandOn(Vector3 floor, ENT_Player p = null) => floor + Vector3.up * (FeetOffset(p) + FloorClearance);

        /// <summary>Layers the local player's body collides with, minus the player layer itself (remote proxies, own body).</summary>
        public static int WorldMask(ENT_Player p = null)
        {
            p = p ?? ENT_Player.playerObject;
            if (p == null) return Physics.DefaultRaycastLayers;
            int layer = p.gameObject.layer, mask = 0;
            for (int i = 0; i < 32; i++) if (!Physics.GetIgnoreLayerCollision(layer, i)) mask |= 1 << i;
            return mask & ~(1 << layer);
        }

        /// <summary>Would the capsule at pivot <paramref name="pivot"/> overlap world geometry?</summary>
        public static bool Blocked(Vector3 pivot, int mask, ENT_Player p = null)
        {
            float half = FeetOffset(p), r = Radius(p);
            // the capsule's sphere centres, slightly shrunk so touching the floor does not count
            var bottom = pivot + Vector3.up * (-half + r + 0.05f);
            var top = pivot + Vector3.up * Mathf.Max(-half + r + 0.05f, half - r - 0.05f);
            return Physics.CheckCapsule(bottom, top, r * 0.95f, mask, QueryTriggerInteraction.Ignore);
        }

        /// <summary>
        /// Floor under <paramref name="near"/> (searched from <paramref name="above"/> m above it, down to
        /// <paramref name="below"/> m under it) and the free standing pivot on it. False if there is no floor (walkable
        /// normal) or the body would start inside geometry there.
        /// </summary>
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
