using System;
using System.Collections.Generic;

namespace ClimbTogether.Networking
{
    /// <summary>What one hand of a player holds (player grabbing, see Game/Players/PlayerGrab).</summary>
    public enum GrabTarget : byte { None = 0, World = 1, Player = 2 }

    public struct GrabHand
    {
        public GrabTarget Kind;
        /// <summary>The held player's peer id when <see cref="Kind"/> is Player.</summary>
        public byte Peer;

        public static GrabHand None => default;
        public static GrabHand World => new GrabHand { Kind = GrabTarget.World };
        public static GrabHand OnPlayer(byte peer) => new GrabHand { Kind = GrabTarget.Player, Peer = peer };
        public bool IsPlayer => Kind == GrabTarget.Player;
        public bool Equals(GrabHand o) => Kind == o.Kind && (Kind != GrabTarget.Player || Peer == o.Peer);
        public override string ToString() => Kind == GrabTarget.Player ? "#" + Peer : Kind.ToString().ToLowerInvariant();
    }

    /// <summary>The support state of one player: what each hand holds and whether the feet are on the ground.</summary>
    public struct GrabLinks
    {
        public byte Peer;
        public GrabHand H0, H1;
        public bool Grounded;

        public GrabHand Hand(int i) => i == 0 ? H0 : H1;
        public int HandsOn(byte peer) => (H0.IsPlayer && H0.Peer == peer ? 1 : 0) + (H1.IsPlayer && H1.Peer == peer ? 1 : 0);
        public bool HoldsAnyPlayer => H0.IsPlayer || H1.IsPlayer;
        public bool HoldsPlayer(byte peer) => HandsOn(peer) > 0;

        /// <summary>Supports carrying this player's weight: every holding hand counts 1, the ground counts <see cref="ChainMath.GroundSupport"/>.</summary>
        public float SupportCount =>
            (H0.Kind != GrabTarget.None ? 1f : 0f) + (H1.Kind != GrabTarget.None ? 1f : 0f) + (Grounded ? ChainMath.GroundSupport : 0f);

        public bool SameAs(in GrabLinks o) => Peer == o.Peer && H0.Equals(o.H0) && H1.Equals(o.H1) && Grounded == o.Grounded;
        public override string ToString() => $"#{Peer}[{H0},{H1}{(Grounded ? ",ground" : "")}]";
    }

    /// <summary>Minimal Unity-free vector for the impulse math.</summary>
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

    /// <summary>
    /// Pure math of player chains (player grabbing). Every player has unit mass. A player who hangs from other players
    /// passes their weight (their own plus everything hanging from them) to their supports, split evenly between the
    /// supports: each holding hand (wall or player) counts one, standing on the ground counts <see cref="GroundSupport"/>.
    /// The links form a forest (the host refuses loops), so loads are a finite sum.
    /// </summary>
    public static class ChainMath
    {
        /// <summary>The ground carries this many hands' worth of a standing player's weight.</summary>
        public const float GroundSupport = 2f;
        /// <summary>Recursion guard (at most 4 players; a bad table can never recurse forever).</summary>
        public const int MaxDepth = 8;

        public static bool TryGet(IReadOnlyList<GrabLinks> all, byte peer, out GrabLinks links)
        {
            if (all != null)
                for (int i = 0; i < all.Count; i++)
                    if (all[i].Peer == peer) { links = all[i]; return true; }
            links = default;
            return false;
        }

        /// <summary>
        /// True when <paramref name="grabber"/> grabbing <paramref name="target"/> would close a loop (or is a self grab):
        /// the target already hangs, directly or through others, from the grabber.
        /// </summary>
        public static bool WouldCycle(IReadOnlyList<GrabLinks> all, byte grabber, byte target)
        {
            if (grabber == target) return true;
            return Reaches(all, target, grabber, 0);
        }

        /// <summary>Does <paramref name="from"/> hang (through player links) from <paramref name="to"/>?</summary>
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

        /// <summary>Any player link loop in the table (self grabs included)?</summary>
        public static bool HasCycle(IReadOnlyList<GrabLinks> all)
        {
            if (all == null) return false;
            for (int i = 0; i < all.Count; i++)
                if (Reaches(all, all[i].Peer, all[i].Peer, 0)) return true;
            return false;
        }

        /// <summary>Share of <paramref name="grabber"/>'s weight that rests on <paramref name="supporter"/> (0..1).</summary>
        public static float ShareOn(in GrabLinks grabber, byte supporter)
        {
            int n = grabber.HandsOn(supporter);
            if (n == 0) return 0f;
            float s = grabber.SupportCount;
            return s > 0f ? n / s : 0f;
        }

        /// <summary>Effective mass carried by <paramref name="peer"/>: 1 (own body) + the weight of everything hanging from them.</summary>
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

        /// <summary>Total mass of the chain hanging from (and including) <paramref name="peer"/>, ignoring splits: player count.</summary>
        public static int ChainSize(IReadOnlyList<GrabLinks> all, byte peer) => ChainSize(all, peer, 0);

        private static int ChainSize(IReadOnlyList<GrabLinks> all, byte peer, int depth)
        {
            int n = 1;
            if (all == null || depth > MaxDepth) return n;
            for (int i = 0; i < all.Count; i++)
                if (all[i].Peer != peer && all[i].HoldsPlayer(peer)) n += ChainSize(all, all[i].Peer, depth + 1);
            return n;
        }

        /// <summary>Grip-stamina drain multiplier of a hanging player carrying <paramref name="load"/> (factor 1: drain ∝ load).</summary>
        public static float DrainMultiplier(float load, float factor)
        {
            if (!(load > 1f) || !(factor > 0f)) return 1f;
            return 1f + (load - 1f) * factor;
        }

        /// <summary>Climbing speed multiplier for a loaded hanging player: 1/sqrt(load), at least <paramref name="min"/>.</summary>
        public static float ClimbFactor(float load, float min = 0.35f)
        {
            if (!(load > 1f)) return 1f;
            float f = 1f / (float)Math.Sqrt(load);
            return f < min ? min : f;
        }

        /// <summary>
        /// The velocity change a grabber's holds gave it during one physics step: the measured change minus what gravity
        /// alone would have done. Positive up when the holds keep the grabber from falling.
        /// </summary>
        public static Vec3 Support(Vec3 velBefore, Vec3 velAfter, Vec3 gravityStep) => velAfter - velBefore - gravityStep;

        /// <summary>
        /// Reaction on one supporter (Newton's third law, equal unit masses): minus the support, times the share of the
        /// grabber's holding hands on that supporter, times <paramref name="gain"/> (&lt; 1 keeps the delayed network
        /// loop stable; 1 would be exact momentum conservation).
        /// </summary>
        public static Vec3 Reaction(Vec3 support, int handsOnSupporter, int holdingHands, float gain)
        {
            if (handsOnSupporter <= 0 || holdingHands <= 0 || !(gain > 0f)) return Vec3.Zero;
            float share = Math.Min(1f, handsOnSupporter / (float)holdingHands);
            return -support * (share * gain);
        }
    }
}
