using System;
using System.Collections.Generic;
using ClimbTogether.Networking;

namespace ClimbTogether.Tests
{
    /// <summary>Ack window, delta baselines and ack promotion.</summary>
    public static class ReplDeltaTests
    {
        private static byte[] B(params byte[] b) => b;

        [Test]
        public static void SeqMathWraps()
        {
            Assert.True(SeqMath.Newer(1, 0));
            Assert.True(SeqMath.Newer(0, 65535), "0 is newer than 65535");
            Assert.True(!SeqMath.Newer(65535, 0));
            Assert.True(!SeqMath.Newer(5, 5));
            Assert.Equal(-2, SeqMath.Diff(65534, 0));
        }

        [Test]
        public static void AckWindowTracksHistoryAndDuplicates()
        {
            var w = new AckWindow();
            Assert.True(w.Receive(10));
            Assert.True(!w.Receive(10), "duplicate");
            Assert.True(w.Receive(12));
            Assert.Equal((ushort)12, w.Latest);
            Assert.Equal(0b10u, w.Mask, "10 is latest-2 -> bit 1");
            Assert.True(w.Receive(11), "late but inside window");
            Assert.True(!w.Receive(11), "late duplicate");
            Assert.Equal(0b11u, w.Mask);
            Assert.True(w.Receive(12 + 40));
            Assert.True(!w.Receive(12), "too old");
            Assert.True(w.Contains(52) && !w.Contains(51));

            var x = new AckWindow();
            for (int i = 0; i < 20; i++) Assert.True(x.Receive((ushort)(65530 + i)), "wrap " + i);
            Assert.Equal((ushort)13, x.Latest);
            Assert.True(x.Contains(65535) && x.Contains(0));

            var y = new AckWindow();
            y.Receive(0); y.Receive(32);
            Assert.True(y.Contains(0), "exactly 32 behind is still in the window");
        }

        [Test]
        public static void DeltaSuppressionAfterAck()
        {
            var ch = new DeltaChannel<int>();
            var s1 = B(1, 2, 3);
            Assert.True(!ch.IsUpToDate(7, s1), "never sent");
            ushort seq = ch.BeginPacket(); ch.Add(7, s1); ch.EndPacket();
            Assert.True(!ch.IsUpToDate(7, s1), "sent but not acked yet: keep resending");
            Assert.Equal(1, ch.OnAck(seq, 0));
            Assert.True(ch.IsUpToDate(7, B(1, 2, 3)), "acked identical bytes are suppressed");
            Assert.True(!ch.IsUpToDate(7, B(1, 2, 4)), "changed bytes go out");
            Assert.Equal(0, ch.OnAck(seq, 0), "duplicate ack is idempotent");

            ch.Forget(7);
            Assert.True(!ch.IsUpToDate(7, s1), "forget forces a resend");
            ch.SetBaseline(7, s1);
            Assert.True(ch.IsUpToDate(7, s1));
            ch.Remove(7);
            Assert.True(!ch.IsUpToDate(7, s1));
        }

        [Test]
        public static void OlderAckDoesNotOverrideNewerBaseline()
        {
            var ch = new DeltaChannel<int>();
            ushort a = ch.BeginPacket(); ch.Add(1, B(1)); ch.EndPacket();
            ushort b = ch.BeginPacket(); ch.Add(1, B(2)); ch.EndPacket();
            ch.OnAck(b, 0);
            Assert.True(ch.IsUpToDate(1, B(2)));
            ch.OnAck(a, 0); // late ack of the older packet
            Assert.True(ch.IsUpToDate(1, B(2)), "baseline must stay at the newer state");
            // Ack bitfield path: latest=b+1 (empty), bit for a
            ushort c = ch.BeginPacket(); ch.Add(1, B(3)); ch.EndPacket();
            ch.Forget(1);
            ch.OnAck(c, 0);
            Assert.True(!ch.IsUpToDate(1, B(3)), "acks of packets sent before Forget are ignored");
        }

        [Test]
        public static void RingReuseCountsLoss()
        {
            var ch = new DeltaChannel<int>();
            for (int i = 0; i < DeltaChannel<int>.RingSize + 10; i++) { ch.BeginPacket(); ch.Add(1, B((byte)i)); ch.EndPacket(); }
            Assert.Equal(10L, ch.PacketsLost);
            Assert.Equal(DeltaChannel<int>.RingSize, ch.InFlight);
        }

        /// <summary>
        /// Simulates a sender and a receiver over a channel that drops 20% of snapshots AND 20% of acks. Invariants:
        /// the acked baseline never claims something the receiver does not have, the receiver converges to the final
        /// state, and once everything is acked nothing more is sent (delta suppression).
        /// </summary>
        [Test]
        public static void AckPromotionUnderTwentyPercentLoss()
        {
            var rng = new Random(1234);
            const int Objects = 6;
            var ch = new DeltaChannel<int>();
            var recvWindow = new AckWindow();
            var senderValue = new int[Objects];
            var receiverValue = new int[Objects];
            for (int i = 0; i < Objects; i++) receiverValue[i] = -1;
            int sentLate = 0, delivered = 0, dropped = 0;

            for (int tick = 0; tick < 1200; tick++)
            {
                bool changing = tick < 600;
                if (changing) for (int i = 0; i < Objects; i++) if (rng.NextDouble() < 0.3) senderValue[i]++;

                // sender: one packet with everything not up to date
                var items = new List<(int key, byte[] data)>();
                for (int i = 0; i < Objects; i++)
                {
                    var data = BitConverter.GetBytes(senderValue[i]);
                    if (!ch.IsUpToDate(i, data)) items.Add((i, data));
                }
                if (items.Count > 0)
                {
                    if (tick >= 900) sentLate++;
                    ushort seq = ch.BeginPacket();
                    foreach (var it in items) ch.Add(it.key, it.data);
                    ch.EndPacket();
                    if (rng.NextDouble() >= 0.2)
                    {
                        delivered++;
                        if (recvWindow.Receive(seq))
                            foreach (var it in items) receiverValue[it.key] = Math.Max(receiverValue[it.key], BitConverter.ToInt32(it.data, 0));
                    }
                    else dropped++;
                }

                // receiver: ack with its next tick (acks get lost too)
                if (recvWindow.AckPending)
                {
                    recvWindow.AckPending = false;
                    if (rng.NextDouble() >= 0.2) ch.OnAck(recvWindow.Latest, recvWindow.Mask);
                }

                // invariant: baseline <= what the receiver really has
                for (int i = 0; i < Objects; i++)
                    if (ch.TryGetBaseline(i, out var bl))
                        Assert.True(BitConverter.ToInt32(bl, 0) <= receiverValue[i], $"tick {tick}: baseline ahead of receiver for {i}");
            }

            Assert.True(dropped > 0 && delivered > dropped, "loss was simulated");
            for (int i = 0; i < Objects; i++)
            {
                Assert.Equal(senderValue[i], receiverValue[i], "receiver converged for " + i);
                Assert.True(ch.IsUpToDate(i, BitConverter.GetBytes(senderValue[i])), "baseline promoted for " + i);
            }
            Assert.Equal(0, sentLate, "nothing is sent once everything is acknowledged");
        }
    }
}
