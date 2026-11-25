using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClimbTogether.Networking
{
    /// <summary>
    /// Replicator implementation, part 1: per-object bookkeeping, registration hooks, resets and authority.
    /// Topology: the host is the hub. The host sends every object's state to every client (its own objects from
    /// WriteState, client-owned objects from the latest relayed bytes); a client only sends the objects it has
    /// authority over, to the host. Unreliable snapshots carry deltas against each receiver's acked baseline.
    /// </summary>
    public static partial class Replicator
    {
        /// <summary>Per registered object.</summary>
        internal sealed class Entry
        {
            public NetObject Obj;
            public NetId Id;
            /// <summary>Last WriteState result (array is replaced, never mutated, when the state changes).</summary>
            public byte[] Current;
            public int CurrentTick = -1;
            public bool WriteFailedLogged, ReadFailedLogged;
            /// <summary>ReliableState objects: last bytes sent reliably.</summary>
            public byte[] ReliableLast;
            public double ReliableLastSend = double.NegativeInfinity;
            /// <summary>Host only: latest state received from the owning client, relayed to the other clients.</summary>
            public byte[] RelayData;
            public double RelayTime;
            public ushort RelayEpoch;
            /// <summary>Sample time of the last applied remote state (drops reordered older states).</summary>
            public double LastApplied = double.NegativeInfinity;
        }

        /// <summary>Everything about the link to one remote peer (client: only the host).</summary>
        internal sealed class PeerChannel
        {
            public readonly byte Peer;
            /// <summary>Outgoing: baselines acked by that peer.</summary>
            public readonly DeltaChannel<NetId> Delta = new DeltaChannel<NetId>();
            public readonly SendScheduler<NetId, Cand> Scheduler;
            public readonly Dictionary<NetId, double> LastSend = new Dictionary<NetId, double>();
            /// <summary>Incoming: snapshots received from that peer (acked back each tick).</summary>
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
        private static uint _dynHighWater;
        private static int _tickId;

        // ---- additive public API (see report) ----

        /// <summary>Current authority epoch of an object (0 = never transferred).</summary>
        public static ushort AuthorityEpoch(NetId id) => _auth.EpochOf(id);

        /// <summary>Number of states waiting for their object to be registered.</summary>
        public static int PendingCount => _pending.Count;

        /// <summary>
        /// Scene reload hook (called on Game-Main unload): drops destroyed objects and all transient replication state
        /// (pending states, spawn queues, baselines, stale authority records) but keeps surviving registrations and
        /// the dynamic id counter, so ids never repeat within a session.
        /// </summary>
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

        // ---- partial hooks of the contract ----

        static partial void OnRegistered(NetObject obj)
        {
            var id = obj.Id;
            if (id.IsDynamic && id.DynamicOwner == Net.LocalPeer) NoteDynamicId(id);
            if (_auth.TryGet(id, out var rec)) obj.Authority = rec.Peer; // a transfer arrived before the object existed
            else _auth.Ensure(id, obj.Authority);

            var e = new Entry { Obj = obj, Id = id };
            _entries[id] = e;
            _entryListDirty = true;
            if (!Net.Active) return;
            if (_pending.Contains(id)) _applyQueue.Add(e);          // applied at the next Tick (after OnNetRegistered)
            else if (obj.Authority != Net.LocalPeer) RequestStateFor(id, obj.Authority);
        }

        static partial void OnUnregistered(NetObject obj)
        {
            var id = obj.Id;
            if (_entries.TryGetValue(id, out var e) && (e.Obj == obj || e.Obj == null)) { _entries.Remove(id); _entryListDirty = true; }
            foreach (var ch in _channels.Values) { ch.Delta.Remove(id); ch.LastSend.Remove(id); ch.Scheduler.Forget(id); }
            if (_auth.TryGet(id, out var r) && r.Epoch == 0) _auth.Remove(id); // transferred records survive (object may stream back in)
        }

        static partial void OnReset()
        {
            _entries.Clear(); _entryList.Clear(); _entryListDirty = false;
            foreach (var ch in _channels.Values) ch.ResetBaselines();
            _auth.Clear(); _pending.Clear(); _applyQueue.Clear(); _needState.Clear();
            if (Net.Active) { if (_dynCounter < _dynHighWater) _dynCounter = _dynHighWater; } // never reuse ids in a session
            else _dynHighWater = 0;
            NetSpawner.ResetState();
        }

        static partial void MarkDirtyImpl(NetObject obj)
        {
            if (obj == null || !obj.IsRegistered) return;
            if (_entries.TryGetValue(obj.Id, out var e)) { e.ReliableLast = null; e.ReliableLastSend = double.NegativeInfinity; e.CurrentTick = -1; }
            foreach (var ch in _channels.Values) ch.Forget(obj.Id);
        }

        // ---- authority ----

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

        /// <summary>Applies an authority change on this machine (table already updated).</summary>
        private static void ApplyAuthorityLocal(NetId id, byte peer)
        {
            if (_entries.TryGetValue(id, out var e))
            {
                e.RelayData = null; e.ReliableLast = null; e.ReliableLastSend = double.NegativeInfinity;
                if (_pending.Contains(id)) _applyQueue.Add(e); // state from the new owner that overtook this change
            }
            foreach (var ch in _channels.Values) ch.Forget(id); // everyone gets a full state from the new owner
            if (TryGet(id, out var o) && o.Authority != peer)
            {
                byte old = o.Authority;
                o.Authority = peer;
                try { o.OnAuthorityChanged(old, peer); } catch (Exception ex) { CtLog.Error("OnAuthorityChanged " + o.name, ex); }
            }
        }

        /// <summary>Records authority carried by a spawn or join entry (before/without registration).</summary>
        internal static void ApplyAuthorityRecord(NetId id, byte peer, ushort epoch, bool force)
        {
            bool changed = force ? _auth.Set(id, peer, epoch) : _auth.Apply(id, peer, epoch);
            if (changed) ApplyAuthorityLocal(id, peer);
        }

        // ---- session lifecycle (called by ReplicationModule) ----

        internal static void OnSessionStarted()
        {
            _channels.Clear(); _syncedPeers.Clear();
            _pending.Clear(); _applyQueue.Clear(); _needState.Clear();
            foreach (var e in _entries.Values) { e.RelayData = null; e.ReliableLast = null; e.LastApplied = double.NegativeInfinity; }
            _lastNetTick = 0; _lastHousekeeping = 0;
            ReplStats.Reset();
        }

        internal static void OnSessionEnded()
        {
            ResetAll();
            _channels.Clear(); _syncedPeers.Clear();
            _dynHighWater = 0; _dynCounter = 0;
        }

        internal static void OnPeerLeft(byte peer)
        {
            _channels.Remove(peer);
            _syncedPeers.Remove(peer);
            if (!Net.IsHost) return;
            foreach (var id in _auth.OwnedBy(peer)) SetAuthorityImpl(id, NetConst.HostPeer);
        }

        // ---- helpers ----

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

        /// <summary>Host → that client; client → host (the hub).</summary>
        private static Target TargetFor(byte peer) => Net.IsHost ? Target.ToPeer(peer) : Target.Host;

        /// <summary>Host: send to every connected client except <paramref name="except"/>.</summary>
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

        /// <summary>Queue "I have no state for this object" towards whoever can resend it.</summary>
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

        /// <summary>WriteState once per net tick; returns the same array while the bytes do not change.</summary>
        private static byte[] CurrentBytes(Entry e)
        {
            if (e.CurrentTick == _tickId) return e.Current;
            e.CurrentTick = _tickId;
            _scratch.Reset();
            try { e.Obj.WriteState(_scratch); }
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
