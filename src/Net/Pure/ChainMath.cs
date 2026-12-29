using System;
using System.Collections.Generic;

namespace ClimbTogether.Networking
{
    public enum GrabTarget : byte { None = 0, World = 1, Player = 2, Rope = 3 }

    public struct GrabHand
    {
        public GrabTarget Kind;
        public byte Peer;

        public static GrabHand None => default;
        public static GrabHand World => new GrabHand { Kind = GrabTarget.World };
        public static GrabHand Rope => new GrabHand { Kind = GrabTarget.Rope };
        public static GrabHand OnPlayer(byte peer) => new GrabHand { Kind = GrabTarget.Player, Peer = peer };
        public bool IsPlayer => Kind == GrabTarget.Player;
        public bool Equals(GrabHand o) => Kind == o.Kind && (Kind != GrabTarget.Player || Peer == o.Peer);
        public override string ToString() => Kind == GrabTarget.Player ? "#" + Peer : Kind.ToString().ToLowerInvariant();
    }

    public struct GrabLinks
    {
        public byte Peer;
        public GrabHand H0, H1;
        public bool Grounded;

        public GrabHand Hand(int i) => i == 0 ? H0 : H1;
        public int HandsOn(byte peer) => (H0.IsPlayer && H0.Peer == peer ? 1 : 0) + (H1.IsPlayer && H1.Peer == peer ? 1 : 0);
        public bool HoldsAnyPlayer => H0.IsPlayer || H1.IsPlayer;
        public bool HoldsPlayer(byte peer) => HandsOn(peer) > 0;

        public float SupportCount =>
            (H0.Kind != GrabTarget.None ? 1f : 0f) + (H1.Kind != GrabTarget.None ? 1f : 0f) + (Grounded ? ChainMath.GroundSupport : 0f);

        public bool SameAs(in GrabLinks o) => Peer == o.Peer && H0.Equals(o.H0) && H1.Equals(o.H1) && Grounded == o.Grounded;
        public override string ToString() => $"#{Peer}[{H0},{H1}{(Grounded ? ",ground" : "")}]";
    }

    public struct Vec3
    {
        public float X, Y, Z;
        public Vec3(float x, float y, float z) { X = x; Y = y; Z = z; }
        public static Vec3 Zero => default;
        public static Vec3 operator +(Vec3 a, Vec3 b) => new Vec3(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static Vec3 operator -(Vec3 a, Vec3 b) => new Vec3(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static Vec3 operator -(Vec3 a) => new Vec3(-a.X, -a.Y, -a.Z);
        public static Vec3 operator *(Vec3 a, float k) => new Vec3(a.X * k, a.Y * k, a.Z * k);
        public float Magnitude => (float)Math.Sqrt(X * X + Y * Y + Z * Z);
        public bool IsFinite => !(float.IsNaN(X) || float.IsNaN(Y) || float.IsNaN(Z) || float.IsInfinity(X) || float.IsInfinity(Y) || float.IsInfinity(Z));
        public Vec3 ClampMagnitude(float max)
        {
            float m = Magnitude;
            return m > max && m > 0f ? this * (max / m) : this;
        }
        public override string ToString() => $"({X:0.0000},{Y:0.0000},{Z:0.0000})";
    }

    public static class ChainMath
    {
        public const float GroundSupport = 2f;
        public const float BodyHoldDrain = 0.5f;
        public const int MaxDepth = 8;

        public static bool TryGet(IReadOnlyList<GrabLinks> all, byte peer, out GrabLinks links)
        {
            if (all != null)
                for (int i = 0; i < all.Count; i++)
                    if (all[i].Peer == peer) { links = all[i]; return true; }
            links = default;
            return false;
        }

        public static bool WouldCycle(IReadOnlyList<GrabLinks> all, byte grabber, byte target)
        {
            if (grabber == target) return true;
            return Reaches(all, target, grabber, 0);
        }

        public static bool Reaches(IReadOnlyList<GrabLinks> all, byte from, byte to, int depth)
        {
            if (depth > MaxDepth || !TryGet(all, from, out var l)) return false;
            for (int h = 0; h < 2; h++)
            {
                var hand = l.Hand(h);
                if (!hand.IsPlayer) continue;
                if (hand.Peer == to) return true;
                if (hand.Peer != from && Reaches(all, hand.Peer, to, depth + 1)) return true;
            }
            return false;
        }

        public static bool HasCycle(IReadOnlyList<GrabLinks> all)
        {
            if (all == null) return false;
            for (int i = 0; i < all.Count; i++)
                if (Reaches(all, all[i].Peer, all[i].Peer, 0)) return true;
            return false;
        }

        public static float ShareOn(in GrabLinks grabber, byte supporter)
        {
            int n = grabber.HandsOn(supporter);
            if (n == 0) return 0f;
            float s = grabber.SupportCount;
            return s > 0f ? n / s : 0f;
        }

        public static float Load(IReadOnlyList<GrabLinks> all, byte peer) => Load(all, peer, 0);

        private static float Load(IReadOnlyList<GrabLinks> all, byte peer, int depth)
        {
            float load = 1f;
            if (all == null || depth > MaxDepth) return load;
            for (int i = 0; i < all.Count; i++)
            {
                var q = all[i];
                if (q.Peer == peer) continue;
                float share = ShareOn(in q, peer);
                if (share > 0f) load += share * Load(all, q.Peer, depth + 1);
            }
            return load;
        }

        public static int ChainSize(IReadOnlyList<GrabLinks> all, byte peer) => ChainSize(all, peer, 0);

        private static int ChainSize(IReadOnlyList<GrabLinks> all, byte peer, int depth)
        {
            int n = 1;
            if (all == null || depth > MaxDepth) return n;
            for (int i = 0; i < all.Count; i++)
                if (all[i].Peer != peer && all[i].HoldsPlayer(peer)) n += ChainSize(all, all[i].Peer, depth + 1);
            return n;
        }

        public static float DrainMultiplier(float load, float factor)
        {
            if (!(load > 1f) || !(factor > 0f)) return 1f;
            return 1f + (load - 1f) * factor;
        }

        public static float ClimbFactor(float load, float min = 0.35f)
        {
            if (!(load > 1f)) return 1f;
            float f = 1f / (float)Math.Sqrt(load);
            return f < min ? min : f;
        }

        public static Vec3 Support(Vec3 velBefore, Vec3 velAfter, Vec3 gravityStep) => velAfter - velBefore - gravityStep;

        public static Vec3 Reaction(Vec3 support, int handsOnSupporter, int holdingHands, float gain)
        {
            if (handsOnSupporter <= 0 || holdingHands <= 0 || !(gain > 0f)) return Vec3.Zero;
            float share = Math.Min(1f, handsOnSupporter / (float)holdingHands);
            return -support * (share * gain);
        }
    }
}
