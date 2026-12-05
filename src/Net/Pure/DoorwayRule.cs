using System;
using System.Collections.Generic;

namespace ClimbTogether.Networking
{
    /// <summary>
    /// The opening a door closes: an oriented box (centre, three unit axes, half extents along them) that holds the
    /// door's panel at its closed pose and everything it sweeps through on its way there from where it is now.
    /// <see cref="Thin"/> is the axis of the panel's thickness: the normal of the door plane.
    /// </summary>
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

    /// <summary>Why a player blocks a door-closing switch.</summary>
    public enum DoorwayBlock : byte
    {
        None = 0,
        /// <summary>Stands in the opening (or within <see cref="DoorwayRule.DepthMargin"/> of the panel's faces).</summary>
        InDoorway = 1,
        /// <summary>On the other side of the door from the presser, close to it: closing would shut them out.</summary>
        FarSide = 2,
    }

    /// <summary>A player as the doorway rule sees them.</summary>
    public struct DoorwayPlayer
    {
        public byte Peer;
        public bool Alive;
        /// <summary>False when the host has no position for this player (no proxy yet, in a chamber): never blocks.</summary>
        public bool Known;
        public Vec3 Pos;
        public DoorwayPlayer(byte peer, bool alive, bool known, Vec3 pos) { Peer = peer; Alive = alive; Known = known; Pos = pos; }
    }

    /// <summary>
    /// "May this switch close that door now?" Pure rule, unit-tested (tests/DoorwayTests.cs). Used by the host for every
    /// door-closing switch (Game/Interact/DoorSwitches.cs).
    /// <list type="bullet">
    /// <item><b>In the doorway</b>: a living player whose position, in the door's frame, lies within the swept door box
    /// grown by <see cref="DepthMargin"/> along the door normal and <see cref="SideMargin"/> along its width and height.</item>
    /// <item><b>Far side</b>: a living player on the other side of the door plane from the presser (beyond the doorway
    /// box) and in the space right behind the door: at most <see cref="FarDepth"/> m from the plane and at most
    /// <see cref="FarLateral"/> m beyond the door's edges along its width and height. Closing would shut them out.
    /// Players further away are not this door's business (the level's own gated zones handle the route).</item>
    /// <item>The presser's side comes from the presser's position; when that lies in the plane band (or is unknown) the
    /// switch's own position is used; when that is ambiguous too, only the doorway test applies.</item>
    /// <item>Dead / spectating players and players whose position is unknown never block. The presser counts like
    /// everyone else: a presser standing in the doorway is refused too.</item>
    /// </list>
    /// </summary>
    public static class DoorwayRule
    {
        /// <summary>Along the door normal: a body this close to the panel's faces stands in the opening.</summary>
        public const float DepthMargin = 1.25f;
        /// <summary>Along the door's width and height (player radius).</summary>
        public const float SideMargin = 0.4f;
        /// <summary>Far-side volume: this far behind the door plane...</summary>
        public const float FarDepth = 20f;
        /// <summary>...and this far beyond the door's edges along its width and height.</summary>
        public const float FarLateral = 8f;
        /// <summary>A passable door: its largest closed-pose extent is at least this (m)...</summary>
        public const float MinDoorLong = 1.2f;
        /// <summary>...and its second largest at least this (m). Smaller "doors" are switch handles, flaps, props.</summary>
        public const float MinDoorShort = 0.7f;

        public static float Dot(Vec3 a, Vec3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

        /// <summary>Coordinates of <paramref name="p"/> in the door's frame (relative to its centre).</summary>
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

        /// <summary>-1 / +1: which side of the door plane; 0: within the doorway depth (in the plane band).</summary>
        public static int SideOf(in Doorway d, Vec3 p)
        {
            float n = Comp(Local(d, p), d.Thin);
            float band = d.HalfOf(d.Thin) + DepthMargin;
            return n > band ? 1 : n < -band ? -1 : 0;
        }

        /// <summary>Is the point in the space right behind / in front of the door (the far-side volume, either side)?</summary>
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

        /// <summary>The presser's side: presser position first, then the switch position; 0 = unknown.</summary>
        public static int PresserSide(in Doorway d, Vec3? presser, Vec3? switchPos)
        {
            int s = presser.HasValue ? SideOf(d, presser.Value) : 0;
            if (s == 0 && switchPos.HasValue) s = SideOf(d, switchPos.Value);
            return s;
        }

        /// <summary>Why one player blocks the switch (None = does not).</summary>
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

        /// <summary>Every player that blocks closing this door, with the reason.</summary>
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

        /// <summary>Index of the smallest half extent (the panel's thickness).</summary>
        public static int ThinAxis(Vec3 half) => half.X <= half.Y && half.X <= half.Z ? 0 : half.Y <= half.Z ? 1 : 2;

        /// <summary>Is a closed panel of these half extents big enough to walk or climb through?</summary>
        public static bool DoorSized(Vec3 half)
        {
            float a = half.X * 2f, b = half.Y * 2f, c = half.Z * 2f;
            float hi = Math.Max(a, Math.Max(b, c));
            float lo = Math.Min(a, Math.Min(b, c));
            float mid = a + b + c - hi - lo;
            return hi >= MinDoorLong && mid >= MinDoorShort;
        }

        /// <summary>The smallest box along the given unit axes that holds every point (centre and half extents).</summary>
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

        /// <summary>
        /// The doorway of a door: <paramref name="closed"/> = the panel's points at its closed pose (sets the thin axis and
        /// the door-size test), <paramref name="swept"/> = extra points it passes through while closing (current pose,
        /// midway). False when the panel is not door-sized.
        /// </summary>
        public static bool Build(Vec3 ax, Vec3 ay, Vec3 az, IList<Vec3> closed, IList<Vec3> swept, out Doorway d)
        {
            d = default;
            if (!Fit(ax, ay, az, closed, out _, out var panelHalf)) return false;
            if (!DoorSized(panelHalf)) return false;
            var all = new List<Vec3>(closed);
            if (swept != null) all.AddRange(swept);
            Fit(ax, ay, az, all, out var c, out var h);
            // the thickness axis stays the panel's; a swinging door's sweep makes the box deep along its normal, and the
            // whole swept volume counts as the doorway (the panel passes there)
            d = new Doorway { Center = c, AxisX = ax, AxisY = ay, AxisZ = az, Half = h, Thin = ThinAxis(panelHalf) };
            return true;
        }

        /// <summary>Player-facing refusal text, e.g. "Wait — Alex is still in the doorway".</summary>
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
