using System;
using System.Collections.Generic;
using System.Linq;
using ClimbTogether.Networking;

namespace ClimbTogether.Tests
{
    /// <summary>Budget scheduler, chunk reassembly, authority epochs, pending store, LOD.</summary>
    public static class ReplSchedulingTests
    {
        [Test]
        public static void BudgetIsFairForEqualWeights()
        {
            // 10 always-changing objects of 100 B, budget 1000 B/s at 10 ticks/s -> one object per tick.
            var s = new SendScheduler<int, int>(1000f, 100f);
            var counts = new int[10];
            var picked = new List<KeyValuePair<int, int>>();
            long bytes = 0;
            for (int tick = 0; tick < 1000; tick++)
            {
                s.Bucket.Refill(0.1);
                for (int i = 0; i < 10; i++) s.Offer(i, 1f, 100, i);
                picked.Clear();
                s.Select(picked);
                foreach (var p in picked) { counts[p.Key]++; bytes += 100; }
            }
            foreach (var c in counts) Assert.True(c >= 95 && c <= 105, "fair share, got " + string.Join(",", counts));
            Assert.True(bytes <= 1000 * 100 + 100 + 100, "budget respected: " + bytes);
        }

        [Test]
        public static void BudgetFollowsWeightsWithoutStarvation()
        {
            // near object weight 1, far object weight 0.25, room for one per tick
            var s = new SendScheduler<string, int>(100f, 10f);
            int near = 0, far = 0;
            var picked = new List<KeyValuePair<string, int>>();
            for (int tick = 0; tick < 1000; tick++)
            {
                s.Bucket.Refill(0.1);
                s.Offer("near", 1f, 10, 0);
                s.Offer("far", 0.25f, 10, 0);
                picked.Clear();
                s.Select(picked);
                foreach (var p in picked) if (p.Key == "near") near++; else far++;
            }
            Assert.True(far > 100, "far object is not starved: " + far);
            Assert.True(near > far * 2, $"near gets more: {near} vs {far}");
        }

        [Test]
        public static void OversizedItemStillGoesOutAndRepaysDebt()
        {
            var s = new SendScheduler<int, int>(1000f, 200f);
            var picked = new List<KeyValuePair<int, int>>();
            s.Offer(1, 1f, 5000, 0);
            s.Select(picked);
            Assert.Equal(1, picked.Count, "big item sent while budget positive");
            int ticks = 0;
            while (!s.Bucket.CanSpend) { s.Bucket.Refill(0.1); ticks++; }
            Assert.True(ticks >= 48 && ticks <= 50, "debt repaid at the configured rate: " + ticks);
        }

        [Test]
        public static void ChunksReassembleOutOfOrderWithDuplicates()
        {
            var data = new byte[50000];
            new Random(7).NextBytes(data);
            var chunks = Chunker.Split(data, 16 * 1024);
            Assert.Equal(4, chunks.Count);
            Assert.Equal(16384, chunks[0].Length);
            var a = new ChunkAssembler();
            byte[] done;
            Assert.Equal(ChunkAssembler.Result.Accepted, a.Add(5, 3, 4, chunks[3], out done));
            Assert.Equal(ChunkAssembler.Result.Accepted, a.Add(5, 1, 4, chunks[1], out done));
            Assert.Equal(ChunkAssembler.Result.Duplicate, a.Add(5, 1, 4, chunks[1], out done));
            Assert.Equal(ChunkAssembler.Result.Accepted, a.Add(5, 0, 4, chunks[0], out done));
            Assert.Equal(ChunkAssembler.Result.Complete, a.Add(5, 2, 4, chunks[2], out done));
            Assert.True(done.SequenceEqual(data), "payload intact");
            Assert.Equal(ChunkAssembler.Result.Duplicate, a.Add(5, 2, 4, chunks[2], out done), "late duplicate after completion");
            Assert.Equal(ChunkAssembler.Result.Stale, a.Add(4, 0, 1, new byte[1], out done), "older transfer");
        }

        [Test]
        public static void ChunkAssemblerValidatesAndSupersedes()
        {
            var a = new ChunkAssembler();
            byte[] done;
            Assert.Equal(ChunkAssembler.Result.Rejected, a.Add(1, 2, 2, new byte[1], out done), "index out of range");
            Assert.Equal(ChunkAssembler.Result.Rejected, a.Add(1, 0, 0, new byte[1], out done), "zero count");
            Assert.Equal(ChunkAssembler.Result.Rejected, a.Add(1, 0, 2, new byte[20000], out done), "chunk too large");
            Assert.Equal(ChunkAssembler.Result.Accepted, a.Add(1, 0, 3, new byte[] { 1 }, out done));
            Assert.Equal(ChunkAssembler.Result.Rejected, a.Add(1, 1, 5, new byte[] { 2 }, out done), "count mismatch");
            // a resync starts before the first transfer finished: the newer one wins
            Assert.Equal(ChunkAssembler.Result.Complete, a.Add(2, 0, 1, new byte[] { 9 }, out done));
            Assert.Equal(9, done[0]);
            Assert.Equal(ChunkAssembler.Result.Stale, a.Add(1, 1, 3, new byte[] { 2 }, out done));
            var empty = Chunker.Split(new byte[0]);
            Assert.Equal(1, empty.Count);
            Assert.Equal(ChunkAssembler.Result.Complete, a.Add(3, 0, 1, empty[0], out done));
            Assert.Equal(0, done.Length);
        }

        [Test]
        public static void EpochRejectsStaleAuthorityAndState()
        {
            var id = NetId.Dynamic(0, 42);
            var host = new AuthorityTable();
            host.Ensure(id, 0);
            Assert.True(host.IsCurrent(id, 0, 0));
            ushort e1 = host.Bump(id, 2);          // client 2 grabs the prop
            Assert.Equal((ushort)1, e1);
            Assert.True(host.IsCurrent(id, 2, 1), "new owner's state accepted");
            Assert.True(!host.IsCurrent(id, 0, 0), "old owner's in-flight state rejected");
            Assert.True(!host.IsCurrent(id, 2, 0), "right peer, stale epoch rejected");
            ushort e2 = host.Bump(id, 0);          // released
            Assert.True(!host.IsCurrent(id, 2, e1), "release under an old epoch rejected");
            Assert.Equal((ushort)2, e2);

            var client = new AuthorityTable();
            client.Ensure(id, 0);
            Assert.True(client.Apply(id, 0, e2), "newer epoch applied even if an intermediate change was missed");
            Assert.True(!client.Apply(id, 2, e1), "late, older change ignored");
            Assert.True(!client.Apply(id, 0, e2), "duplicate ignored");
            Assert.True(client.IsStale(id, e1) && !client.IsStale(id, e2));
            Assert.Equal((byte)0, client.TryGet(id, out var r) ? r.Peer : (byte)255);

            // wrap-around: epoch 65535 -> 0 is still newer
            var w = new AuthorityTable();
            w.Set(id, 1, 65535);
            Assert.True(w.Apply(id, 3, 0));
            Assert.True(w.IsStale(id, 65535));
        }

        [Test]
        public static void PendingStoreKeepsNewestBoundedAndExpires()
        {
            var p = new PendingStore<int>(capacity: 3, ttlSeconds: 5);
            Assert.True(p.Put(1, new byte[] { 1 }, time: 10, epoch: 0, now: 0));
            Assert.True(!p.Put(1, new byte[] { 0 }, time: 9, epoch: 0, now: 0.1), "older state does not replace newer");
            Assert.True(p.Put(1, new byte[] { 2 }, time: 11, epoch: 0, now: 0.2));
            p.Put(2, new byte[0], 1, 0, 1); p.Put(3, new byte[0], 1, 0, 2); p.Put(4, new byte[0], 1, 0, 3);
            Assert.Equal(3, p.Count);
            Assert.True(!p.Contains(1), "oldest arrival evicted when over capacity");
            Assert.Equal(1, p.Expire(6.5), "entry 2 (arrival 1) expired");
            Assert.True(p.TryTake(4, out var e) && !p.Contains(4));
            Assert.Equal(3.0, e.Arrival);
        }

        [Test]
        public static void RelevanceLodFactor()
        {
            Assert.Equal(1f, RelevanceLod.Factor(10, 100));
            Assert.Equal(1f, RelevanceLod.Factor(40, 100));
            Assert.Near(0.25f, RelevanceLod.Factor(100, 100), 1e-4f);
            Assert.Near(0.625f, RelevanceLod.Factor(70, 100), 1e-4f);
            Assert.Equal(0f, RelevanceLod.Factor(100.5f, 100));
        }

        [Test]
        public static void RateCounterWindows()
        {
            var c = new RateCounter();
            c.Update(0);
            c.Add(30);
            c.Update(0.5);
            Assert.Equal(0f, c.PerSecond);
            c.Update(1.5);
            Assert.Near(20f, c.PerSecond, 0.01f);
            Assert.Equal(30L, c.Total);
        }
    }
}
