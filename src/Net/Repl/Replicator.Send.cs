using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClimbTogether.Networking
{
    /// <summary>Replicator implementation, part 2: the per-frame tick and the sending side.</summary>
    public static partial class Replicator
    {
        /// <summary>Estimated per-packet cost (message id/length, seq, time, blob length, transport header).</summary>
        private const int PacketOverhead = 24;

        private static double _lastNetTick, _lastHousekeeping;
        private static readonly List<PeerChannel> _receivers = new List<PeerChannel>(4);
        private static readonly List<KeyValuePair<NetId, Cand>> _picked = new List<KeyValuePair<NetId, Cand>>(64);
        private static readonly BitWriter _body = new BitWriter(ReplLimits.MaxSnapshotBody + 64);
        private static readonly List<Entry> _applyTmp = new List<Entry>();

        static partial void TickImpl()
        {
            if (!Net.Active) return;
            double now = Net.Time;

            if (_applyQueue.Count > 0) ProcessApplyQueue();
            NetSpawner.Tick(now);
            if (_needState.Count > 0) FlushNeedState();

            double since = now - _lastNetTick;
            double period = 1.0 / Math.Max(1, ReplConfig.NetTickRate);
            if (since >= 0 && since < period * 0.95) return;
            float dt = (float)Math.Min(Math.Max(since, 0.0), 0.25);
            _lastNetTick = now;
            _tickId++;

            SendAcks();
            SendStates(now, dt);

            if (now - _lastHousekeeping >= 1.0 || now < _lastHousekeeping) Housekeeping(now);
        }

        private static void ProcessApplyQueue()
        {
            _applyTmp.Clear();
            _applyTmp.AddRange(_applyQueue);
            _applyQueue.Clear();
            foreach (var e in _applyTmp)
            {
                var obj = e.Obj;
                if (obj == null || !obj.IsRegistered) continue;
                if (!_pending.TryTake(e.Id, out var p))
                {
                    if (obj.Authority != Net.LocalPeer) RequestStateFor(e.Id, obj.Authority);
                    continue;
                }
                if (_auth.IsStale(e.Id, p.Epoch)) continue;
                if (Net.IsHost && obj.Authority != Net.LocalPeer)
                {
                    if (!_auth.IsCurrent(e.Id, obj.Authority, p.Epoch)) continue;
                    SetRelay(e, p.Data, p.Time, p.Epoch);
                }
                ApplyState(e, p.Data, p.Time);
            }
        }

        private static void FlushNeedState()
        {
            _needState.Sort((a, b) => a.Value.CompareTo(b.Value));
            var ids = new List<NetId>(ReplLimits.MaxNeedStateIds);
            for (int i = 0; i < _needState.Count; i++)
            {
                byte peer = _needState[i].Value;
                ids.Add(_needState[i].Key);
                bool last = i + 1 == _needState.Count || _needState[i + 1].Value != peer;
                if (!last && ids.Count < ReplLimits.MaxNeedStateIds) continue;
                if (peer == NetConst.HostPeer || Net.GetPeer(peer) != null)
                    Net.Send(new ReplNeedState { Ids = ids.ToArray() }, TargetFor(peer), Delivery.Reliable);
                ids.Clear();
            }
            _needState.Clear();
        }

        private static void SendAcks()
        {
            foreach (var ch in _channels.Values)
            {
                if (!ch.Incoming.AckPending) continue;
                ch.Incoming.AckPending = false;
                Net.Send(new ReplAck { Latest = ch.Incoming.Latest, Mask = ch.Incoming.Mask }, TargetFor(ch.Peer), Delivery.Unreliable);
            }
        }

        private static void CollectReceivers()
        {
            _receivers.Clear();
            if (Net.IsHost)
            {
                var ps = Net.Peers;
                for (int i = 0; i < ps.Count; i++)
                {
                    var p = ps[i];
                    if (p == null || p.IsLocal || p.Id == Net.LocalPeer) continue;
                    if (!p.InGame && !_syncedPeers.Contains(p.Id)) continue; // world not built there yet
                    _receivers.Add(GetChannel(p.Id));
                }
            }
            else _receivers.Add(GetChannel(NetConst.HostPeer));
        }

        private static void SendStates(double now, float dt)
        {
            CollectReceivers();
            float rate = Math.Max(1024, ReplConfig.BudgetBytesPerSec);
            float burst = Math.Max(rate * ReplConfig.BurstSeconds, ReplLimits.MaxSnapshotBody + PacketOverhead);
            foreach (var ch in _receivers)
            {
                var b = ch.Scheduler.Bucket;
                b.RatePerSec = rate; b.Burst = burst; b.Refill(dt);
            }

            double halfTick = 0.5 / Math.Max(1, ReplConfig.NetTickRate);
            bool isHost = Net.IsHost;
            byte local = Net.LocalPeer;
            var list = EntryList();
            for (int i = 0; i < list.Count; i++)
            {
                var e = list[i];
                var obj = e.Obj;
                if (obj == null || !obj.IsRegistered) continue;

                bool own = obj.Authority == local;
                ushort epoch = _auth.EpochOf(e.Id);
                bool relay = !own && isHost && e.RelayData != null && e.RelayEpoch == epoch;
                if (!own && !relay) continue;

                if (obj.ReliableState)
                {
                    if (own) SendReliableIfChanged(e, now, epoch, halfTick);
                    continue; // client-owned reliable objects are relayed on receipt
                }
                if (_receivers.Count == 0) continue;

                float hz = SafeRate(obj);
                for (int r = 0; r < _receivers.Count; r++)
                {
                    var ch = _receivers[r];
                    if (ch.Peer == obj.Authority) continue;
                    float f = isHost ? Relevance(obj, ch.Peer) : 1f;
                    if (f <= 0f) continue;
                    if (ch.LastSend.TryGetValue(e.Id, out var last) && now - last < 1.0 / (hz * f) - halfTick) continue;

                    var data = own ? CurrentBytes(e) : e.RelayData;
                    if (data == null) continue;
                    if (ch.Delta.IsUpToDate(e.Id, data))
                    {
                        ch.LastSend[e.Id] = now;
                        ch.Scheduler.Forget(e.Id);
                        continue;
                    }
                    ch.Scheduler.Offer(e.Id, f, EntrySize(e.Id, epoch, data.Length),
                        new Cand { E = e, Data = data, Time = own ? now : e.RelayTime, Epoch = epoch });
                }
            }

            foreach (var ch in _receivers) Pack(ch, now);
        }

        private static float SafeRate(NetObject obj)
        {
            float hz;
            try { hz = obj.SendRateHz; } catch { hz = 10f; }
            return hz > 0.05f ? hz : 0.05f;
        }

        /// <summary>Distance LOD factor of <paramref name="obj"/> for <paramref name="peer"/>'s player (1 when unknown).</summary>
        private static float Relevance(NetObject obj, byte peer)
        {
            try
            {
                if (obj.AlwaysRelevant) return 1f;
                var p = PlayerRegistry.Get(peer);
                if (p == null || (p.TargetObject == null && p.Position == Vector3.zero)) return 1f;
                return RelevanceLod.Factor(Vector3.Distance(obj.RelevancePosition, p.Position), obj.RelevanceRadius,
                    ReplConfig.LodFullFraction, ReplConfig.LodMinFactor);
            }
            catch (Exception) { return 1f; }
        }

        private static void Pack(PeerChannel ch, double now)
        {
            _picked.Clear();
            ch.Scheduler.Select(_picked);
            if (_picked.Count == 0) return;

            bool open = false;
            ushort seq = 0;
            _body.Reset();
            foreach (var kv in _picked)
            {
                var id = kv.Key;
                var c = kv.Value;
                int size = EntrySize(id, c.Epoch, c.Data.Length);
                if (size > ReplLimits.MaxSnapshotBody)
                {
                    // too big for one datagram: deliver reliably, the receiver then has it for sure
                    Net.Send(new ReplReliableState { Id = id, Epoch = c.Epoch, Time = c.Time, Data = c.Data }, TargetFor(ch.Peer), Delivery.Reliable);
                    ch.Delta.SetBaseline(id, c.Data);
                    ch.LastSend[id] = now;
                    ReplStats.StatesSent.Add(); ReplStats.BytesSent.Add(c.Data.Length);
                    continue;
                }
                if (open && _body.ByteLength + size > ReplLimits.MaxSnapshotBody) { Flush(ch, seq, now); open = false; }
                if (!open) { seq = ch.Delta.BeginPacket(); open = true; }

                id.Write(_body);
                _body.WriteVarUInt(c.Epoch);
                _body.WriteVarUInt(OffsetMs(now, c.Time));
                _body.WriteVarUInt((uint)c.Data.Length);
                _body.WriteBytes(c.Data, 0, c.Data.Length);
                ch.Delta.Add(id, c.Data);
                ch.LastSend[id] = now;
                ReplStats.StatesSent.Add();
            }
            if (open) Flush(ch, seq, now);
        }

        private static void Flush(PeerChannel ch, ushort seq, double now)
        {
            var body = _body.ToArray();
            _body.Reset();
            ch.Delta.EndPacket();
            Net.Send(new ReplSnapshot { Seq = seq, Time = now, Body = body }, TargetFor(ch.Peer), Delivery.Unreliable);
            ch.Scheduler.Bucket.Spend(PacketOverhead);
            ReplStats.SnapshotsSent.Add();
            ReplStats.BytesSent.Add(body.Length + PacketOverhead);
        }

        private static void SendReliableIfChanged(Entry e, double now, ushort epoch, double halfTick)
        {
            float hz = SafeRate(e.Obj);
            if (now - e.ReliableLastSend < 1.0 / hz - halfTick) return;
            var data = CurrentBytes(e);
            if (data == null) return;
            if (e.ReliableLast != null && (ReferenceEquals(e.ReliableLast, data) || new ReadOnlySpan<byte>(e.ReliableLast).SequenceEqual(data))) return;
            e.ReliableLast = data;
            e.ReliableLastSend = now;
            var msg = new ReplReliableState { Id = e.Id, Epoch = epoch, Time = now, Data = data };
            if (Net.IsHost) Net.Send(msg, Target.Others, Delivery.Reliable);
            else Net.Send(msg, Target.Host, Delivery.Reliable);
            ReplStats.ReliableSent.Add();
            ReplStats.BytesSent.Add(data.Length + PacketOverhead);
        }

        private static void Housekeeping(double now)
        {
            _lastHousekeeping = now;
            _pending.Capacity = ReplConfig.MaxPendingStates;
            _pending.Ttl = ReplConfig.PendingStateTtl;
            _pending.Expire(now);

            // objects destroyed without NetObject.OnDestroy reaching Unregister (subclass forgot base.OnDestroy())
            List<NetId> dead = null;
            foreach (var kv in _entries) if (kv.Value.Obj == null) (dead ?? (dead = new List<NetId>())).Add(kv.Key);
            if (dead != null)
            {
                foreach (var id in dead)
                {
                    _entries.Remove(id);
                    if (_objects.TryGetValue(id, out var o) && o == null) _objects.Remove(id);
                    foreach (var ch in _channels.Values) { ch.Delta.Remove(id); ch.LastSend.Remove(id); ch.Scheduler.Forget(id); }
                }
                _entryListDirty = true;
                CtLog.Debug($"Replicator: removed {dead.Count} destroyed objects that were never unregistered");
            }

            NetSpawner.Housekeeping();

            int inFlight = 0; long lost = 0;
            foreach (var ch in _channels.Values) { inFlight += ch.Delta.InFlight; lost += ch.Delta.PacketsLost; }
            ReplStats.InFlight = inFlight;
            ReplStats.PacketsLost = lost;
            ReplStats.Receivers = _receivers.Count;
            ReplStats.Update(now);
        }

        // ---- encoding helpers ----

        private static uint OffsetMs(double now, double t)
        {
            double ms = (now - t) * 1000.0;
            if (!(ms > 0)) return 0;
            return ms > 600000 ? 600000u : (uint)Math.Round(ms);
        }

        private static int VarSize(uint v) => v < (1u << 7) ? 1 : v < (1u << 14) ? 2 : v < (1u << 21) ? 3 : v < (1u << 28) ? 4 : 5;

        /// <summary>Upper bound of an entry's encoded size (time offset counted as 3 bytes).</summary>
        private static int EntrySize(NetId id, ushort epoch, int len) => VarSize(id.Value) + VarSize(epoch) + 3 + VarSize((uint)len) + len;
    }
}
