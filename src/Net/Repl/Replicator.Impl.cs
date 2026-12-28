using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClimbTogether.Networking
{
    public static partial class Replicator
    {
        internal sealed class Entry
        {
            public NetObject Obj;
            public NetId Id;
            public byte[] Current;
            public int CurrentTick = -1;
            public double WrittenAt = double.NegativeInfinity;
            public bool WriteFailedLogged, ReadFailedLogged;
            public byte[] ReliableLast;
            public double ReliableLastSend = double.NegativeInfinity;
            public byte[] RelayData;
            public double RelayTime;
            public ushort RelayEpoch;
            public double LastApplied = double.NegativeInfinity;
        }

        internal sealed class PeerChannel
        {
            public readonly byte Peer;
            public readonly DeltaChannel<NetId> Delta = new DeltaChannel<NetId>();
            public readonly SendScheduler<NetId, Cand> Scheduler;
            public readonly Dictionary<NetId, double> LastSend = new Dictionary<NetId, double>();
            public readonly AckWindow Incoming = new AckWindow();

            public PeerChannel(byte peer)
            {
                Peer = peer;
                Scheduler = new SendScheduler<NetId, Cand>(ReplConfig.BudgetBytesPerSec, ReplConfig.BudgetBytesPerSec * ReplConfig.BurstSeconds);
            }

            public void ResetBaselines() { Delta.ResetBaselines(); LastSend.Clear(); Scheduler.Clear(); }

            public void Forget(NetId id) { Delta.Forget(id); LastSend.Remove(id); Scheduler.Forget(id); }
        }

        internal struct Cand { public Entry E; public byte[] Data; public double Time; public ushort Epoch; }

        private static readonly Dictionary<NetId, Entry> _entries = new Dictionary<NetId, Entry>();
        private static readonly List<Entry> _entryList = new List<Entry>();
        private static bool _entryListDirty;
        private static readonly Dictionary<byte, PeerChannel> _channels = new Dictionary<byte, PeerChannel>();
        private static readonly AuthorityTable _auth = new AuthorityTable();
        private static readonly PendingStore<NetId> _pending = new PendingStore<NetId>(ReplConfig.MaxPendingStates, ReplConfig.PendingStateTtl);
        private static readonly HashSet<byte> _syncedPeers = new HashSet<byte>();
        private static readonly List<Entry> _applyQueue = new List<Entry>();
        private static readonly List<KeyValuePair<NetId, byte>> _needState = new List<KeyValuePair<NetId, byte>>();
        private static readonly BitWriter _scratch = new BitWriter(256);
        private const uint DynamicIdGap = 4096;
        private static uint _dynHighWater;
        private static readonly uint[] _slotCounters = new uint[NetConst.MaxPlayers];
        private static readonly bool[] _slotUsed = new bool[NetConst.MaxPlayers];
        private static int _tickId;


        public static ushort AuthorityEpoch(NetId id) => _auth.EpochOf(id);

        public static int PendingCount => _pending.Count;

        public static void ForgetSynced(byte peer) => _syncedPeers.Remove(peer);

        public static void ResetScene()
        {
            var dead = new List<NetId>();
            foreach (var kv in _objects) if (kv.Value == null) dead.Add(kv.Key);
            foreach (var kv in _entries) if (kv.Value.Obj == null) dead.Add(kv.Key);
            foreach (var id in dead) { _objects.Remove(id); _entries.Remove(id); }
            _entryListDirty = true;
            foreach (var ch in _channels.Values) ch.ResetBaselines();
            _auth.RemoveWhere((id, r) => !_objects.ContainsKey(id));
            _pending.Clear(); _applyQueue.Clear(); _needState.Clear();
            NetSpawner.ResetScene();
            CtLog.Debug($"Replicator.ResetScene: dropped {dead.Count}, kept {_objects.Count}");
        }


        static partial void OnRegistered(NetObject obj)
        {
            var id = obj.Id;
            if (id.IsDynamic && id.DynamicOwner == Net.LocalPeer) NoteDynamicId(id);
            if (_auth.TryGet(id, out var rec)) obj.Authority = rec.Peer;
            else _auth.Ensure(id, obj.Authority);

            var e = new Entry { Obj = obj, Id = id };
            _entries[id] = e;
            _entryListDirty = true;
            if (!Net.Active) return;
            if (_pending.Contains(id)) _applyQueue.Add(e);
            else if (obj.Authority != Net.LocalPeer) RequestStateFor(id, obj.Authority);
        }

        static partial void OnUnregistered(NetObject obj)
        {
            var id = obj.Id;
            if (_entries.TryGetValue(id, out var e) && (e.Obj == obj || e.Obj == null)) { _entries.Remove(id); _entryListDirty = true; }
            foreach (var ch in _channels.Values) { ch.Delta.Remove(id); ch.LastSend.Remove(id); ch.Scheduler.Forget(id); }
            if (_auth.TryGet(id, out var r) && r.Epoch == 0) _auth.Remove(id);
        }

        static partial void OnReset()
        {
            _entries.Clear(); _entryList.Clear(); _entryListDirty = false;
            foreach (var ch in _channels.Values) ch.ResetBaselines();
            _auth.Clear(); _pending.Clear(); _applyQueue.Clear(); _needState.Clear();
            if (Net.Active) { if (_dynCounter < _dynHighWater) _dynCounter = _dynHighWater; }
            else _dynHighWater = 0;
            NetSpawner.ResetState();
        }

        static partial void MarkDirtyImpl(NetObject obj)
        {
            if (obj == null || !obj.IsRegistered) return;
            if (_entries.TryGetValue(obj.Id, out var e)) { e.ReliableLast = null; e.ReliableLastSend = double.NegativeInfinity; e.CurrentTick = -1; }
            foreach (var ch in _channels.Values) ch.Forget(obj.Id);
        }


        static partial void SetAuthorityImpl(NetId id, byte peer)
        {
            if (id.IsNone || !Net.IsHost) return;
            if (peer != NetConst.HostPeer && Net.GetPeer(peer) == null) { CtLog.Warn($"SetAuthority {id}: peer {peer} is not connected"); return; }
            if (_auth.TryGet(id, out var r) && r.Peer == peer) return;
            ushort epoch = _auth.Bump(id, peer);
            ApplyAuthorityLocal(id, peer);
            Net.Send(new ReplAuthority { Id = id, Peer = peer, Epoch = epoch }, Target.Others);
            CtLog.Debug($"Authority {id} -> peer {peer} (epoch {epoch})");
        }

        static partial void RequestAuthorityImpl(NetId id)
        {
            if (id.IsNone || !Net.Active) return;
            if (Net.IsHost)
            {
                if (TryGet(id, out var o) && o.Authority != Net.LocalPeer && SafeCanTransfer(o, Net.LocalPeer)) SetAuthorityImpl(id, Net.LocalPeer);
                return;
            }
            Net.Send(new ReplAuthorityRequest { Id = id, Epoch = _auth.EpochOf(id) }, Target.Host);
        }

        static partial void ReleaseAuthorityImpl(NetId id)
        {
            if (id.IsNone || !Net.Active) return;
            if (Net.IsHost) { SetAuthorityImpl(id, NetConst.HostPeer); return; }
            if (!_entries.TryGetValue(id, out var e) || e.Obj == null || e.Obj.Authority != Net.LocalPeer) return;
            e.CurrentTick = -1;
            var final = CurrentBytes(e);
            Net.Send(new ReplAuthorityRelease { Id = id, Epoch = _auth.EpochOf(id), Time = Net.Time, FinalState = final ?? Array.Empty<byte>() }, Target.Host);
        }

        private static bool SafeCanTransfer(NetObject o, byte requester)
        {
            try { return o.CanTransferAuthority(requester); }
            catch (Exception ex) { CtLog.Error("CanTransferAuthority " + o.name, ex); return false; }
        }

        private static void ApplyAuthorityLocal(NetId id, byte peer)
        {
            if (_entries.TryGetValue(id, out var e))
            {
                e.RelayData = null; e.ReliableLast = null; e.ReliableLastSend = double.NegativeInfinity;
                e.LastApplied = double.NegativeInfinity;
                if (_pending.Contains(id)) _applyQueue.Add(e);
            }
            foreach (var ch in _channels.Values) ch.Forget(id);
            if (TryGet(id, out var o) && o.Authority != peer)
            {
                byte old = o.Authority;
                o.Authority = peer;
                try { o.OnAuthorityChanged(old, peer); } catch (Exception ex) { CtLog.Error("OnAuthorityChanged " + o.name, ex); }
            }
        }

        internal static void ApplyAuthorityRecord(NetId id, byte peer, ushort epoch, bool force)
        {
            bool changed = force ? _auth.Set(id, peer, epoch) : _auth.Apply(id, peer, epoch);
            if (changed) ApplyAuthorityLocal(id, peer);
        }


        internal static void OnSessionStarted()
        {
            _channels.Clear(); _syncedPeers.Clear();
            _pending.Clear(); _applyQueue.Clear(); _needState.Clear();
            foreach (var e in _entries.Values) { e.RelayData = null; e.ReliableLast = null; e.LastApplied = double.NegativeInfinity; }
            _lastNetTick = 0; _lastHousekeeping = 0;
            ResetSlots();
            ReplStats.Reset();
        }

        internal static void OnSessionEnded()
        {
            ResetAll();
            _channels.Clear(); _syncedPeers.Clear();
            _dynHighWater = 0; _dynCounter = 0;
            ResetSlots();
        }

        private static void ResetSlots()
        {
            Array.Clear(_slotCounters, 0, _slotCounters.Length);
            Array.Clear(_slotUsed, 0, _slotUsed.Length);
        }

        internal static uint NextSlotStart(byte peer)
        {
            if (peer >= _slotCounters.Length) return 0;
            if (_slotUsed[peer]) _slotCounters[peer] += DynamicIdGap;
            _slotUsed[peer] = true;
            if (_slotCounters[peer] > NetId.MaxDynamicCounter - DynamicIdGap)
            {
                CtLog.Warn($"Dynamic ids of slot {peer} ran out; starting over");
                _slotCounters[peer] = 0;
            }
            return _slotCounters[peer];
        }

        internal static void NoteSlotId(NetId id)
        {
            byte owner = id.DynamicOwner;
            if (id.IsDynamic && owner < _slotCounters.Length && id.DynamicCounter > _slotCounters[owner]) _slotCounters[owner] = id.DynamicCounter;
        }

        internal static void StartDynamicIdsAt(uint counter)
        {
            _dynCounter = counter;
            _dynHighWater = counter;
        }

        internal static void OnPeerLeft(byte peer) => _channels.Remove(peer);

        internal static void OnPeerLeftRun(byte peer)
        {
            _syncedPeers.Remove(peer);
            if (!Net.IsHost) return;
            foreach (var id in _auth.OwnedBy(peer)) SetAuthorityImpl(id, NetConst.HostPeer);
        }


        internal static void NoteDynamicId(NetId id)
        {
            uint c = id.DynamicCounter;
            if (c > _dynHighWater) _dynHighWater = c;
            if (c > _dynCounter) _dynCounter = c;
        }

        internal static void DropPending(NetId id) => _pending.Remove(id);

        internal static void DropPendingForLevel(ushort level)
        {
            ushort key = NetId.LevelInstanceKey(level);
            _pending.RemoveWhere((id, e) => id.IsStatic && id.LevelInstance == key);
        }

        private static PeerChannel GetChannel(byte peer)
        {
            if (!_channels.TryGetValue(peer, out var ch)) _channels[peer] = ch = new PeerChannel(peer);
            return ch;
        }

        private static Target TargetFor(byte peer) => Net.IsHost ? Target.ToPeer(peer) : Target.Host;

        internal static void SendToClients<T>(in T msg, byte except, Delivery delivery) where T : struct, INetMessage
        {
            var ps = Net.Peers;
            for (int i = 0; i < ps.Count; i++)
            {
                var p = ps[i];
                if (p == null || p.Id == Net.LocalPeer || p.Id == except) continue;
                Net.Send(in msg, Target.ToPeer(p.Id), delivery);
            }
        }

        private static void RequestStateFor(NetId id, byte authority)
        {
            if (Net.IsHost)
            {
                if (authority == Net.LocalPeer || Net.GetPeer(authority) == null) return;
                _needState.Add(new KeyValuePair<NetId, byte>(id, authority));
            }
            else _needState.Add(new KeyValuePair<NetId, byte>(id, NetConst.HostPeer));
        }

        private static List<Entry> EntryList()
        {
            if (_entryListDirty)
            {
                _entryList.Clear();
                _entryList.AddRange(_entries.Values);
                _entryListDirty = false;
            }
            return _entryList;
        }

        private const double IdleRewriteSeconds = 1.0;

        private static byte[] CurrentBytes(Entry e)
        {
            if (e.CurrentTick == _tickId) return e.Current;
            bool forced = e.CurrentTick == -1;
            e.CurrentTick = _tickId;
            double age = Net.Time - e.WrittenAt;
            _scratch.Reset();
            try
            {
                if (!forced && e.Current != null && age >= 0.0 && age < IdleRewriteSeconds && e.Obj.StateUnchanged()) return e.Current;
                e.Obj.WriteState(_scratch);
                e.Obj.RememberState();
                e.WrittenAt = Net.Time;
            }
            catch (Exception ex)
            {
                if (!e.WriteFailedLogged) { e.WriteFailedLogged = true; CtLog.Error($"WriteState {e.Id} ({SafeName(e.Obj)})", ex); }
                return e.Current = null;
            }
            int n = _scratch.ByteLength;
            if (n > ReplLimits.MaxStateBytes)
            {
                if (!e.WriteFailedLogged) { e.WriteFailedLogged = true; CtLog.Error($"WriteState {e.Id} ({SafeName(e.Obj)}) wrote {n} bytes (max {ReplLimits.MaxStateBytes})"); }
                return e.Current = null;
            }
            if (e.Current == null || !new ReadOnlySpan<byte>(_scratch.Buffer, 0, n).SequenceEqual(e.Current))
                e.Current = _scratch.ToArray();
            return e.Current;
        }

        private static string SafeName(UnityEngine.Object o) => o != null ? o.name : "<destroyed>";
    }
}
