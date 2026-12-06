using System;
using System.Collections.Generic;

namespace ClimbTogether.Networking
{
    public struct Doorway
    {
        public Vec3 Center;
        public Vec3 AxisX, AxisY, AxisZ;
        public Vec3 Half;
        public int Thin;

        public Vec3 Axis(int i) => i == 0 ? AxisX : i == 1 ? AxisY : AxisZ;
        public float HalfOf(int i) => i == 0 ? Half.X : i == 1 ? Half.Y : Half.Z;
        public override string ToString() => $"c{Center} half{Half} thin={"XYZ"[Thin]} n{Axis(Thin)}";
    }

    public enum DoorwayBlock : byte
    {
        None = 0,
        InDoorway = 1,
        FarSide = 2,
    }

    public struct DoorwayPlayer
    {
        public byte Peer;
        public bool Alive;
        public bool Known;
        public Vec3 Pos;
        public DoorwayPlayer(byte peer, bool alive, bool known, Vec3 pos) { Peer = peer; Alive = alive; Known = known; Pos = pos; }
    }

    public static class DoorwayRule
    {
        public const float DepthMargin = 1.25f;
        public const float SideMargin = 0.4f;
        public const float FarDepth = 20f;
        public const float FarLateral = 8f;
        public const float MinDoorLong = 1.2f;
        public const float MinDoorShort = 0.7f;

        public static float Dot(Vec3 a, Vec3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

        public static Vec3 Local(in Doorway d, Vec3 p)
        {
            var r = p - d.Center;
            return new Vec3(Dot(r, d.AxisX), Dot(r, d.AxisY), Dot(r, d.AxisZ));
        }

        private static float Comp(Vec3 v, int i) => i == 0 ? v.X : i == 1 ? v.Y : v.Z;

        public static bool InDoorway(in Doorway d, Vec3 p)
        {
            var l = Local(d, p);
            for (int i = 0; i < 3; i++)
            {
                float m = i == d.Thin ? DepthMargin : SideMargin;
                if (Math.Abs(Comp(l, i)) > d.HalfOf(i) + m) return false;
            }
            return true;
        }

        public static int SideOf(in Doorway d, Vec3 p)
        {
            float n = Comp(Local(d, p), d.Thin);
            float band = d.HalfOf(d.Thin) + DepthMargin;
            return n > band ? 1 : n < -band ? -1 : 0;
        }

        public static bool NearDoor(in Doorway d, Vec3 p)
        {
            var l = Local(d, p);
            for (int i = 0; i < 3; i++)
            {
                float lim = i == d.Thin ? d.HalfOf(i) + FarDepth : d.HalfOf(i) + FarLateral;
                if (Math.Abs(Comp(l, i)) > lim) return false;
            }
            return true;
        }

        public static int PresserSide(in Doorway d, Vec3? presser, Vec3? switchPos)
        {
            int s = presser.HasValue ? SideOf(d, presser.Value) : 0;
            if (s == 0 && switchPos.HasValue) s = SideOf(d, switchPos.Value);
            return s;
        }

        public static DoorwayBlock Check(in Doorway d, in DoorwayPlayer p, int presserSide)
        {
            if (!p.Alive || !p.Known || !p.Pos.IsFinite) return DoorwayBlock.None;
            if (InDoorway(d, p.Pos)) return DoorwayBlock.InDoorway;
            if (presserSide != 0 && NearDoor(d, p.Pos))
            {
                int s = SideOf(d, p.Pos);
                if (s != 0 && s != presserSide) return DoorwayBlock.FarSide;
            }
            return DoorwayBlock.None;
        }

        public static List<KeyValuePair<byte, DoorwayBlock>> Blockers(in Doorway d, IEnumerable<DoorwayPlayer> players, Vec3? presser, Vec3? switchPos)
        {
            var list = new List<KeyValuePair<byte, DoorwayBlock>>();
            int side = PresserSide(d, presser, switchPos);
            foreach (var p in players)
            {
                var why = Check(d, p, side);
                if (why != DoorwayBlock.None) list.Add(new KeyValuePair<byte, DoorwayBlock>(p.Peer, why));
            }
            return list;
        }

        public static int ThinAxis(Vec3 half) => half.X <= half.Y && half.X <= half.Z ? 0 : half.Y <= half.Z ? 1 : 2;

        public static bool DoorSized(Vec3 half)
        {
            float a = half.X * 2f, b = half.Y * 2f, c = half.Z * 2f;
            float hi = Math.Max(a, Math.Max(b, c));
            float lo = Math.Min(a, Math.Min(b, c));
            float mid = a + b + c - hi - lo;
            return hi >= MinDoorLong && mid >= MinDoorShort;
        }

        public static bool Fit(Vec3 ax, Vec3 ay, Vec3 az, IList<Vec3> points, out Vec3 center, out Vec3 half)
        {
            center = default; half = default;
            if (points == null || points.Count == 0) return false;
            float[] lo = { float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity };
            float[] hi = { float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity };
            Vec3[] axes = { ax, ay, az };
            foreach (var p in points)
            {
                if (!p.IsFinite) continue;
                for (int i = 0; i < 3; i++)
                {
                    float v = Dot(p, axes[i]);
                    if (v < lo[i]) lo[i] = v;
                    if (v > hi[i]) hi[i] = v;
                }
            }
            if (float.IsInfinity(lo[0])) return false;
            float cx = (lo[0] + hi[0]) * 0.5f, cy = (lo[1] + hi[1]) * 0.5f, cz = (lo[2] + hi[2]) * 0.5f;
            center = ax * cx + ay * cy + az * cz;
            half = new Vec3((hi[0] - lo[0]) * 0.5f, (hi[1] - lo[1]) * 0.5f, (hi[2] - lo[2]) * 0.5f);
            return true;
        }

        public static bool Build(Vec3 ax, Vec3 ay, Vec3 az, IList<Vec3> closed, IList<Vec3> swept, out Doorway d)
        {
            d = default;
            if (!Fit(ax, ay, az, closed, out _, out var panelHalf)) return false;
            if (!DoorSized(panelHalf)) return false;
            var all = new List<Vec3>(closed);
            if (swept != null) all.AddRange(swept);
            Fit(ax, ay, az, all, out var c, out var h);
            d = new Doorway { Center = c, AxisX = ax, AxisY = ay, AxisZ = az, Half = h, Thin = ThinAxis(panelHalf) };
            return true;
        }

        public static string WaitText(IList<string> inDoorway, IList<string> farSide)
        {
            var parts = new List<string>();
            if (inDoorway != null && inDoorway.Count > 0)
                parts.Add(Names(inDoorway) + (inDoorway.Count == 1 && inDoorway[0] != "you" ? " is" : " are") + " still in the doorway");
            if (farSide != null && farSide.Count > 0)
                parts.Add(Names(farSide) + " would be left behind on the other side");
            if (parts.Count == 0) return "";
            return "Wait — " + string.Join("; ", parts);
        }

        private static string Names(IList<string> n) =>
            n.Count == 1 ? n[0] : string.Join(", ", Take(n, n.Count - 1)) + " and " + n[n.Count - 1];

        private static IEnumerable<string> Take(IList<string> n, int k) { for (int i = 0; i < k; i++) yield return n[i]; }
    }
}
