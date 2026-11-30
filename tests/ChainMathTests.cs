using System;
using System.Collections.Generic;
using ClimbTogether.Networking;

namespace ClimbTogether.Tests
{
    public static class ChainMathTests
    {
        private static GrabLinks L(byte peer, GrabHand h0, GrabHand h1, bool grounded = false) =>
            new GrabLinks { Peer = peer, H0 = h0, H1 = h1, Grounded = grounded };

        private static GrabHand P(byte peer) => GrabHand.OnPlayer(peer);
        private static GrabHand W => GrabHand.World;
        private static GrabHand N => GrabHand.None;

        [Test]
        public static void SinglePlayerHasUnitLoad()
        {
            var all = new List<GrabLinks> { L(0, W, W) };
            Assert.Near(1f, ChainMath.Load(all, 0), 1e-5f);
            Assert.Near(1f, ChainMath.Load(all, 3), 1e-5f); // unknown peer: own body only
            Assert.Near(1f, ChainMath.DrainMultiplier(1f, 1f), 1e-5f);
            Assert.Near(1f, ChainMath.ClimbFactor(1f), 1e-5f);
        }

        [Test]
        public static void ChainLoadsAddUp()
        {
            // 0 on the wall, 1 hangs from 0 with both hands, 2 from 1, 3 from 2: a chain of 4
            var all = new List<GrabLinks> { L(0, W, W), L(1, P(0), P(0)), L(2, P(1), N), L(3, P(2), P(2)) };
            Assert.Near(4f, ChainMath.Load(all, 0), 1e-5f);
            Assert.Near(3f, ChainMath.Load(all, 1), 1e-5f);
            Assert.Near(2f, ChainMath.Load(all, 2), 1e-5f);
            Assert.Near(1f, ChainMath.Load(all, 3), 1e-5f);
            Assert.Equal(4, ChainMath.ChainSize(all, 0));
            Assert.Near(4f, ChainMath.DrainMultiplier(4f, 1f), 1e-5f);
            Assert.Near(2.5f, ChainMath.DrainMultiplier(4f, 0.5f), 1e-5f);
            Assert.Near(0.5f, ChainMath.ClimbFactor(4f), 1e-5f);
            Assert.True(ChainMath.ClimbFactor(100f) >= 0.35f);
        }

        [Test]
        public static void WeightSplitsBetweenSupports()
        {
            // 1 holds 0 with one hand and the wall with the other: half of 1 rests on 0
            var all = new List<GrabLinks> { L(0, W, W), L(1, P(0), W) };
            Assert.Near(1.5f, ChainMath.Load(all, 0), 1e-5f);
            // 1 stands on the ground and holds 0 with one hand: 1 of 3 supports
            all[1] = L(1, P(0), N, grounded: true);
            Assert.Near(1f + 1f / 3f, ChainMath.Load(all, 0), 1e-5f);
            // two players hanging from 0 (branch): both full weight
            all = new List<GrabLinks> { L(0, W, W), L(1, P(0), N), L(2, P(0), P(0)) };
            Assert.Near(3f, ChainMath.Load(all, 0), 1e-5f);
            // 2 holds both 0 and 1, 1 hangs from 0: 0 carries 1 + 1/2 of 2 through 1 + 1/2 of 2 directly
            all = new List<GrabLinks> { L(0, W, W), L(1, P(0), P(0)), L(2, P(0), P(1)) };
            Assert.Near(0.5f + 1f, ChainMath.Load(all, 1), 1e-5f);
            Assert.Near(1f + 1.5f + 0.5f, ChainMath.Load(all, 0), 1e-5f);
        }

        [Test]
        public static void LoopsAndSelfGrabsAreDetected()
        {
            var all = new List<GrabLinks> { L(0, W, W), L(1, P(0), N), L(2, P(1), N) };
            Assert.True(ChainMath.WouldCycle(all, 1, 1), "self grab");
            Assert.True(ChainMath.WouldCycle(all, 0, 1), "0 grabbing 1 who hangs from 0");
            Assert.True(ChainMath.WouldCycle(all, 0, 2), "0 grabbing 2 (2 -> 1 -> 0)");
            Assert.True(!ChainMath.WouldCycle(all, 2, 0), "2 grabbing 0 directly is fine");
            Assert.True(!ChainMath.WouldCycle(all, 3, 2), "a new player can hang below the chain");
            Assert.True(!ChainMath.HasCycle(all));
            all[0] = L(0, P(2), N);
            Assert.True(ChainMath.HasCycle(all));
            // a corrupted table never recurses forever
            all = new List<GrabLinks> { L(0, P(1), N), L(1, P(0), N) };
            Assert.True(ChainMath.Load(all, 0) < 1e6f);
        }

        [Test]
        public static void SupportAndReaction()
        {
            var g = new Vec3(0f, -0.02f, 0f);
            // hanging still: the hold cancels gravity, the supporter feels the weight (downwards)
            var s = ChainMath.Support(Vec3.Zero, Vec3.Zero, g);
            Assert.Near(0.02f, s.Y, 1e-6f);
            var r = ChainMath.Reaction(s, 2, 2, 1f);
            Assert.Near(-0.02f, r.Y, 1e-6f);
            // one hand on the supporter, one on the wall: half
            Assert.Near(-0.01f, ChainMath.Reaction(s, 1, 2, 1f).Y, 1e-6f);
            Assert.Near(-0.008f, ChainMath.Reaction(s, 1, 2, 0.8f).Y, 1e-6f);
            Assert.Near(0f, ChainMath.Reaction(s, 0, 2, 1f).Y, 1e-6f);
            // free fall together: no support, no reaction
            s = ChainMath.Support(new Vec3(0f, -1f, 0f), new Vec3(0f, -1.02f, 0f), g);
            Assert.Near(0f, s.Magnitude, 1e-6f);
            Assert.Near(5f, new Vec3(3f, 4f, 0f).ClampMagnitude(10f).Magnitude, 1e-5f);
            Assert.Near(2f, new Vec3(3f, 4f, 0f).ClampMagnitude(2f).Magnitude, 1e-5f);
        }

        /// <summary>
        /// Two linked players simulated like in game: the grabber's hold relaxes its velocity toward the supporter's
        /// (seen with a network delay), the reaction reaches the supporter with a delay too.
        /// </summary>
        private sealed class Sim
        {
            public float VA, VB;                 // vertical velocities, grabber / supporter
            public float G;                      // gravity per step (negative)
            public float K = 0.3f, Gain = 0.8f;  // hold relaxation per step, impulse gain
            public bool SupporterPinned;         // supporter hangs on a wall (velocity held at 0)
            public int Delay = 6;                // steps each way
            private readonly Queue<float> _seen = new Queue<float>(), _react = new Queue<float>();
            public float LastReaction;

            public void Step(float kickB = 0f)
            {
                _seen.Enqueue(VB);
                float frame = _seen.Count > Delay ? _seen.Dequeue() : 0f;
                // supporter
                float r = _react.Count > Delay ? _react.Dequeue() : 0f;
                LastReaction = r;
                VB = SupporterPinned ? 0f : VB + G + r + kickB;
                // grabber: gravity, then the hold pulls its velocity toward the frame's
                float before = VA;
                float v = VA + G;
                v = frame + (v - frame) * (1f - K);
                VA = v;
                var s = ChainMath.Support(new Vec3(0f, before, 0f), new Vec3(0f, VA, 0f), new Vec3(0f, G, 0f));
                _react.Enqueue(ChainMath.Reaction(s, 2, 2, Gain).Y);
            }
        }

        [Test]
        public static void HangingGrabberWeighsOnPinnedSupporter()
        {
            var sim = new Sim { G = -0.02f, SupporterPinned = true };
            for (int i = 0; i < 200; i++) sim.Step();
            float v = sim.VA;
            sim.Step();
            Assert.Near(v, sim.VA, 1e-5f, "grabber hangs at a steady (small) sag speed, not falling");
            Assert.True(Math.Abs(sim.VA) < 3f * 0.02f, "sag stays small");
            Assert.Near(0.8f * -0.02f, sim.LastReaction, 1e-4f, "supporter feels the (scaled) weight every step");
        }

        [Test]
        public static void ChainFallsTogetherAtGravity()
        {
            var sim = new Sim { G = -0.02f };
            for (int i = 0; i < 200; i++) sim.Step();
            float v0 = sim.VB;
            for (int i = 0; i < 100; i++) sim.Step();
            float accel = (sim.VB - v0) / 100f;
            Assert.Near(-0.02f, accel, 0.002f, "free-falling chain accelerates at g (no extra gravity)");
            float lag = sim.VA - sim.VB;
            sim.Step();
            Assert.Near(lag, sim.VA - sim.VB, 1e-3f, "grabber falls with the supporter (constant network lag, no drift)");
            Assert.True(Math.Abs(lag) < 0.2f, "lag is a few steps of gravity");
        }

        [Test]
        public static void JumpMomentumIsShared()
        {
            var sim = new Sim { G = 0f };
            sim.Step(kickB: 1f);                               // supporter jumps
            for (int i = 0; i < 400; i++) sim.Step();
            Assert.Near(1f / (1f + sim.Gain), sim.VB, 0.02f, "supporter keeps J/(1+gain)");
            Assert.Near(sim.VB, sim.VA, 0.02f, "grabber is carried at the same speed");
        }
    }
}
