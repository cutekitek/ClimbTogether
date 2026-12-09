using UnityEngine;

namespace ClimbTogether.Game.Players
{
    internal static class Finite
    {
        public static bool Ok(float v) => !float.IsNaN(v) && !float.IsInfinity(v);
        public static bool Ok(Vector3 v) => Ok(v.x) && Ok(v.y) && Ok(v.z);
    }
}
