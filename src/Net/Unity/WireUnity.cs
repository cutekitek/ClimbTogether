using UnityEngine;

namespace ClimbTogether.Networking
{
    /// <summary>Unity type helpers for BitWriter/BitReader. Positions should be level-local (see LevelSpace).</summary>
    public static class WireUnity
    {
        /// <summary>1 cm precision zig-zag varints. ~2-3 bytes/axis for level-local coordinates.</summary>
        public const float PosPrecision = 0.01f;

        public static void WritePos(this BitWriter w, Vector3 p)
        {
            w.WriteFixed(p.x, PosPrecision); w.WriteFixed(p.y, PosPrecision); w.WriteFixed(p.z, PosPrecision);
        }

        public static Vector3 ReadPos(this BitReader r) => new Vector3(r.ReadFixed(PosPrecision), r.ReadFixed(PosPrecision), r.ReadFixed(PosPrecision));

        public static void WriteVector3(this BitWriter w, Vector3 v) { w.WriteFloat(v.x); w.WriteFloat(v.y); w.WriteFloat(v.z); }
        public static Vector3 ReadVector3(this BitReader r) => new Vector3(r.ReadFloat(), r.ReadFloat(), r.ReadFloat());

        /// <summary>Velocity / small vectors as half floats (6 bytes).</summary>
        public static void WriteHalfVector3(this BitWriter w, Vector3 v) { w.WriteHalf(v.x); w.WriteHalf(v.y); w.WriteHalf(v.z); }
        public static Vector3 ReadHalfVector3(this BitReader r) => new Vector3(r.ReadHalf(), r.ReadHalf(), r.ReadHalf());

        /// <summary>Angle in degrees as 16 bits (~0.0055° resolution).</summary>
        public static void WriteAngle(this BitWriter w, float deg) => w.WriteBits((uint)Mathf.RoundToInt(Mathf.Repeat(deg, 360f) / 360f * 65535f), 16);
        public static float ReadAngle(this BitReader r) => r.ReadBits(16) / 65535f * 360f;

        /// <summary>Smallest-three quaternion, 2 + 3×10 bits = 32 bits.</summary>
        public static void WriteRotation(this BitWriter w, Quaternion q)
        {
            q.Normalize();
            float ax = Mathf.Abs(q.x), ay = Mathf.Abs(q.y), az = Mathf.Abs(q.z), aw = Mathf.Abs(q.w);
            int largest = 0; float max = ax;
            if (ay > max) { largest = 1; max = ay; }
            if (az > max) { largest = 2; max = az; }
            if (aw > max) { largest = 3; }
            float sign = q[largest] < 0 ? -1f : 1f;
            w.WriteBits((uint)largest, 2);
            const float r = 0.70710678f;
            for (int i = 0; i < 4; i++)
                if (i != largest) w.WriteRanged(q[i] * sign, -r, r, 10);
        }

        public static Quaternion ReadRotation(this BitReader r)
        {
            int largest = (int)r.ReadBits(2);
            const float k = 0.70710678f;
            var q = new Quaternion();
            float sum = 0f;
            for (int i = 0; i < 4; i++)
            {
                if (i == largest) continue;
                float v = r.ReadRanged(-k, k, 10);
                q[i] = v; sum += v * v;
            }
            q[largest] = Mathf.Sqrt(Mathf.Max(0f, 1f - sum));
            return q;
        }

        public static void WriteNetId(this BitWriter w, NetId id) => id.Write(w);
        public static NetId ReadNetId(this BitReader r) => NetId.Read(r);
    }
}
