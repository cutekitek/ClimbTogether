using System;

namespace ClimbTogether.Networking
{
    /// <summary>Replicator implementation, part 3: message handlers, applying remote state, join-sync full state.</summary>
    public static partial class Replicator
    {
        private static readonly BitReader _reader = new BitReader();

        internal static void InitHandlers()
        {
            Net.On<ReplSnapshot>(OnSnapshot);
            Net.On<ReplAck>(OnAck);
            Net.On<ReplReliableState>(OnReliableState);
            Net.On<ReplAuthority>(OnAuthority);
            Net.On<ReplAuthorityRequest>(OnAuthorityRequest);
            Net.On<ReplAuthorityRelease>(OnAuthorityRelease);
            Net.On<ReplStateBatch>(OnStateBatch);
            Net.On<ReplNeedState>(OnNeedState);
        }

        /// <summary>Host: any connected client. Client: only the host.</summary>
        private static bool ValidSender(in MessageContext ctx)
        {
            if (!Net.Active) return false;
            if (Net.IsHost) return ctx.Sender != Net.LocalPeer && Net.GetPeer(ctx.Sender) != null;
            return ctx.FromHost;
        }

        private static void OnSnapshot(ReplSnapshot m, MessageContext ctx)
        {
            if (!ValidSender(ctx) || m.Body == null) return;
            var ch = GetChannel(ctx.Sender);
            if (!ch.Incoming.Receive(m.Seq)) { ReplStats.Rejected.Add(); return; } // duplicate or ancient
            ReplStats.SnapshotsRecv.Add();
            ReplStats.BytesRecv.Add(m.Body.Length + PacketOverhead);

            var r = new BitReader(m.Body);
            while (!r.AtEnd)
            {
                var id = NetId.Read(r);
                ushort epoch = (ushort)r.ReadVarUInt();
                uint off = r.ReadVarUInt();
                uint len = r.ReadVarUInt();
                if (r.Overflow || len > (uint)(r.BitsRemaining / 8)) { CtLog.Warn($"Malformed snapshot from peer {ctx.Sender}"); break; }
                var data = r.ReadBytes((int)len);
                if (r.Overflow) break;
                ReceiveEntry(ctx.Sender, id, epoch, m.Time - off / 1000.0, data);
            }
        }

        /// <summary>
        /// One incoming object state. Host: accepted only from the object's current authority under the current epoch,
        /// stored for relay and applied. Client: from the host, dropped if sent under an older epoch.
        /// Unknown ids go to the pending store. Returns true if accepted.
        /// </summary>
        private static bool ReceiveEntry(byte sender, NetId id, ushort epoch, double time, byte[] data)
        {
            if (id.IsNone || data == null) return false;
            if (Net.IsHost)
            {
                if (!_auth.IsCurrent(id, sender, epoch)) { ReplStats.Rejected.Add(); return false; }
            }
            else if (_auth.IsStale(id, epoch)) { ReplStats.Rejected.Add(); return false; }

            if (!_entries.TryGetValue(id, out var e) || e.Obj == null)
            {
                _pending.Put(id, data, time, epoch, Net.Time);
                return true;
            }
            if (!Net.IsHost && e.Obj.Authority == Net.LocalPeer)
            {
                // We still think we own it, but the sender is ahead: the (reliable) authority change is in flight.
                // Keep the state; ApplyAuthorityLocal applies it once the change lands (it was acked already).
                if (SeqMath.Newer(epoch, _auth.EpochOf(id))) _pending.Put(id, data, time, epoch, Net.Time);
                return true;
            }
            if (Net.IsHost) SetRelay(e, data, time, epoch);
            ApplyState(e, data, time);
            return true;
        }

        private static void SetRelay(Entry e, byte[] data, double time, ushort epoch)
        {
            if (e.RelayData != null && e.RelayEpoch == epoch && time < e.RelayTime) return;
            e.RelayData = data; e.RelayTime = time; e.RelayEpoch = epoch;
        }

        private static void ApplyState(Entry e, byte[] data, double time)
        {
            var obj = e.Obj;
            if (obj == null || obj.Authority == Net.LocalPeer) return;
            if (time < e.LastApplied) { ReplStats.Rejected.Add(); return; } // reordered older datagram
            e.LastApplied = time;
            _reader.SetBuffer(data, 0, data.Length);
            using (Net.Suppress())
            {
                try { obj.ReadState(_reader, time); ReplStats.StatesRecv.Add(); }
                catch (Exception ex)
                {
                    if (!e.ReadFailedLogged) { e.ReadFailedLogged = true; CtLog.Error($"ReadState {e.Id} ({SafeName(obj)})", ex); }
                }
            }
        }

        private static void OnAck(ReplAck m, MessageContext ctx)
        {
            if (!ValidSender(ctx)) return;
            if (_channels.TryGetValue(ctx.Sender, out var ch)) ch.Delta.OnAck(m.Latest, m.Mask);
        }

        private static void OnReliableState(ReplReliableState m, MessageContext ctx)
        {
            if (!ValidSender(ctx) || m.Data == null) return;
            ReplStats.BytesRecv.Add(m.Data.Length + PacketOverhead);
            if (!ReceiveEntry(ctx.Sender, m.Id, m.Epoch, m.Time, m.Data)) return;
            if (!Net.IsHost) return;
            // a client-owned ReliableState object: the host relays the change to the other clients
            bool reliableObj = !_entries.TryGetValue(m.Id, out var e) || e.Obj == null || e.Obj.ReliableState;
            if (reliableObj) SendToClients(in m, ctx.Sender, Delivery.Reliable);
        }

        private static void OnAuthority(ReplAuthority m, MessageContext ctx)
        {
            if (Net.IsHost || !ValidSender(ctx) || m.Id.IsNone) return;
            if (_auth.Apply(m.Id, m.Peer, m.Epoch)) ApplyAuthorityLocal(m.Id, m.Peer);
        }

        private static void OnAuthorityRequest(ReplAuthorityRequest m, MessageContext ctx)
        {
            if (!Net.IsHost || !ValidSender(ctx) || m.Id.IsNone) return;
            if (!_entries.TryGetValue(m.Id, out var e) || e.Obj == null) { CtLog.Debug($"Authority request {m.Id} from {ctx.Sender}: unknown object"); return; }
            if (m.Epoch != _auth.EpochOf(m.Id)) { CtLog.Debug($"Authority request {m.Id} from {ctx.Sender}: stale epoch {m.Epoch}"); return; }
            if (e.Obj.Authority == ctx.Sender) return;
            if (!SafeCanTransfer(e.Obj, ctx.Sender)) { CtLog.Debug($"Authority request {m.Id} from {ctx.Sender}: denied"); return; }
            SetAuthorityImpl(m.Id, ctx.Sender);
        }

        private static void OnAuthorityRelease(ReplAuthorityRelease m, MessageContext ctx)
        {
            if (!Net.IsHost || !ValidSender(ctx) || m.Id.IsNone) return;
            if (!_auth.IsCurrent(m.Id, ctx.Sender, m.Epoch)) { CtLog.Debug($"Stale authority release {m.Id} from {ctx.Sender}"); return; }
            if (m.FinalState != null && m.FinalState.Length > 0) ReceiveEntry(ctx.Sender, m.Id, m.Epoch, m.Time, m.FinalState);
            SetAuthorityImpl(m.Id, NetConst.HostPeer);
        }

        /// <summary>
        /// The sender registered objects it holds no state for. Host: forget that client's baseline (or resend the
        /// reliable state). Client: same for objects it owns, towards the host.
        /// </summary>
        private static void OnNeedState(ReplNeedState m, MessageContext ctx)
        {
            if (!ValidSender(ctx) || m.Ids == null) return;
            if (Net.IsHost) _syncedPeers.Add(ctx.Sender); // it registers objects, so its world exists: start snapshots
            foreach (var id in m.Ids)
            {
                if (!_entries.TryGetValue(id, out var e) || e.Obj == null) continue;
                var obj = e.Obj;
                if (obj.Authority == ctx.Sender) continue;
                bool own = obj.Authority == Net.LocalPeer;
                if (!own && !Net.IsHost) continue;
                if (obj.ReliableState)
                {
                    ushort epoch = _auth.EpochOf(id);
                    byte[] data; double t;
                    if (own) { e.CurrentTick = -1; data = CurrentBytes(e); t = Net.Time; }
                    else { if (e.RelayData == null || e.RelayEpoch != epoch) continue; data = e.RelayData; t = e.RelayTime; }
                    if (data != null) Net.Send(new ReplReliableState { Id = id, Epoch = epoch, Time = t, Data = data }, TargetFor(ctx.Sender), Delivery.Reliable);
                }
                else GetChannel(ctx.Sender).Forget(id);
            }
        }

        // ---- join sync: full state ----

        /// <summary>
        /// Host: send the full state (and authority) of every registered object to <paramref name="peer"/> reliably,
        /// set those bytes as that peer's baseline and start including the peer in snapshots. Returns the state count.
        /// Entry = { id, authority u8, epoch, timeOffsetMs, len+1 (0 = no state), bytes }.
        /// </summary>
        internal static int SendFullStateTo(byte peer)
        {
            var ch = GetChannel(peer);
            ch.ResetBaselines();
            _syncedPeers.Add(peer);
            _tickId++; // fresh WriteState for everything
            double now = Net.Time;
            var w = new BitWriter(ReplLimits.MaxBatchBody + 1024);
            int states = 0;
            foreach (var e in EntryList())
            {
                var obj = e.Obj;
                if (obj == null || !obj.IsRegistered) continue;
                ushort epoch = _auth.EpochOf(e.Id);
                byte auth = obj.Authority;
                byte[] data = null; double t = now;
                if (auth != peer)
                {
                    if (auth == Net.LocalPeer) data = CurrentBytes(e);
                    else if (e.RelayData != null && e.RelayEpoch == epoch) { data = e.RelayData; t = e.RelayTime; }
                }
                bool separate = data != null && data.Length > ReplLimits.MaxBatchBody / 2;

                if (w.ByteLength + (data != null && !separate ? data.Length : 0) + 16 > ReplLimits.MaxBatchBody) FlushBatch(w, peer, now);
                e.Id.Write(w);
                w.WriteByte(auth);
                w.WriteVarUInt(epoch);
                w.WriteVarUInt(OffsetMs(now, t));
                if (data == null || separate) w.WriteVarUInt(0);
                else { w.WriteVarUInt((uint)data.Length + 1); w.WriteBytes(data, 0, data.Length); }
                if (w.ByteLength >= ReplLimits.BatchFlushAt) FlushBatch(w, peer, now);

                if (data == null) continue;
                if (separate) Net.Send(new ReplReliableState { Id = e.Id, Epoch = epoch, Time = t, Data = data }, Target.ToPeer(peer), Delivery.Reliable);
                if (!obj.ReliableState) ch.Delta.SetBaseline(e.Id, data);
                ch.LastSend[e.Id] = now;
                states++;
            }
            if (w.ByteLength > 0) FlushBatch(w, peer, now);
            return states;
        }

        private static void FlushBatch(BitWriter w, byte peer, double now)
        {
            if (w.ByteLength == 0) return;
            var body = w.ToArray();
            w.Reset();
            Net.Send(new ReplStateBatch { Time = now, Body = body }, Target.ToPeer(peer), Delivery.Reliable);
            ReplStats.BytesSent.Add(body.Length + PacketOverhead);
        }

        private static void OnStateBatch(ReplStateBatch m, MessageContext ctx)
        {
            if (Net.IsHost || !ValidSender(ctx) || m.Body == null) return;
            ReplStats.BytesRecv.Add(m.Body.Length + PacketOverhead);
            var r = new BitReader(m.Body);
            while (!r.AtEnd)
            {
                var id = NetId.Read(r);
                byte auth = r.ReadByte();
                ushort epoch = (ushort)r.ReadVarUInt();
                uint off = r.ReadVarUInt();
                uint lenPlus1 = r.ReadVarUInt();
                if (r.Overflow || lenPlus1 > (uint)(r.BitsRemaining / 8) + 1) { CtLog.Warn("Malformed join state batch"); break; }
                byte[] data = lenPlus1 > 0 ? r.ReadBytes((int)(lenPlus1 - 1)) : null;
                if (r.Overflow || id.IsNone) break;
                ApplyAuthorityRecord(id, auth, epoch, force: true); // join sync is authoritative
                if (data != null) ReceiveEntry(NetConst.HostPeer, id, epoch, m.Time - off / 1000.0, data);
            }
        }
    }
}
