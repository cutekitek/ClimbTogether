using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClimbTogether.Networking
{
    /// <summary>
    /// NetSpawner implementation. Every peer keeps a table of the live dynamic spawns it knows (kind, info, extra,
    /// local instance): receivers use it to run the right despawner, the host replays it to joining peers.
    /// Spawns for a level that is not loaded here yet are queued until <see cref="LevelSpace"/> has it.
    /// Clients announce/despawn through the host, which validates and forwards to the other clients.
    /// </summary>
    public static partial class NetSpawner
    {
        private sealed class Live
        {
            public SpawnInfo Info;
            public byte[] Extra;
            public GameObject Instance;
            public NetObject Obj;
        }

        private struct Queued { public ReplSpawn Msg; public double Arrival; }

        private static readonly Dictionary<NetId, Live> _live = new Dictionary<NetId, Live>();
        private static readonly List<Queued> _queue = new List<Queued>();
        private static readonly List<NetId> _tmpIds = new List<NetId>();
        private static int _materializing;

        // ---- additive public API (see report) ----

        /// <summary>
        /// Game hook: true for an object the despawner must not touch (an item in the local player's inventory). The
        /// object is still unregistered and forgotten; only the destroy / hide is skipped.
        /// </summary>
        public static Func<GameObject, bool> KeepOnDespawn;
        public static int KeptOnDespawn;

        /// <summary>Live dynamic spawns known on this machine.</summary>
        public static int LiveCount => _live.Count;
        /// <summary>Spawns waiting for their level to load.</summary>
        public static int QueuedCount => _queue.Count;

        /// <summary>The local GameObject of a dynamic spawn (null/false if unknown or destroyed).</summary>
        public static bool TryGetInstance(NetId id, out GameObject instance)
        {
            instance = _live.TryGetValue(id, out var l) ? l.Instance : null;
            return instance != null;
        }

        /// <summary>
        /// While a host-side factory runs for a client's <see cref="RequestSpawn"/>: the requesting peer (factories
        /// can validate the request). <see cref="NetConst.InvalidPeer"/> otherwise.
        /// </summary>
        public static byte CurrentRequester { get; private set; } = NetConst.InvalidPeer;

        /// <summary>True while a spawn factory runs (announcements made meanwhile are ignored as duplicates).</summary>
        public static bool IsMaterializing => _materializing > 0;

        internal static void InitHandlers()
        {
            Net.On<ReplSpawn>(OnSpawnMsg);
            Net.On<ReplDespawn>(OnDespawnMsg);
            Net.On<ReplSpawnRequest>(OnSpawnRequest);
        }

        // ---- contract ----

        static partial void AnnounceImpl(ushort kind, GameObject instance, NetObject netObj, Action<BitWriter> writeExtra, byte authority, ref NetId id)
        {
            if (!Net.Active || _materializing > 0) return; // a factory is building the receiving copy: not a new spawn
            if (!NetScene.IsGameplay) return;              // menu/boot scene objects are local decoration
            if (instance == null && netObj == null) return;
            if (!_factories.ContainsKey(kind)) CtLog.Warn($"NetSpawner.Announce: kind {kind} has no factory registered here");

            if (Net.IsHost) { if (authority != NetConst.HostPeer && Net.GetPeer(authority) == null) authority = NetConst.HostPeer; }
            else if (authority != NetConst.HostPeer && authority != Net.LocalPeer) authority = Net.LocalPeer;

            if (netObj != null && netObj.IsRegistered)
            {
                if (!netObj.Id.IsDynamic) { CtLog.Warn($"NetSpawner.Announce: {netObj.name} is registered under static {netObj.Id}"); return; }
                id = netObj.Id;
                authority = netObj.Authority;
            }
            else
            {
                id = Replicator.AllocateDynamicId();
                Replicator.NoteDynamicId(id);
                if (netObj != null) Replicator.Register(netObj, id, authority);
            }

            var tr = instance != null ? instance.transform : netObj.transform;
            var info = new SpawnInfo { Id = id, Kind = kind, Authority = authority };
            Locate(tr, out info.Level, out info.LocalPosition, out info.Rotation);
            var extra = WriteExtra(writeExtra, kind);
            _live[id] = new Live { Info = info, Extra = extra, Instance = instance != null ? instance : netObj.gameObject, Obj = netObj };

            var msg = ToMsg(info, extra, Replicator.AuthorityEpoch(id));
            if (Net.IsHost) Net.Send(msg, Target.Others, Delivery.Reliable);
            else Net.Send(msg, Target.Host, Delivery.Reliable);
            ReplStats.Spawns.Add();
        }

        static partial void DespawnImpl(NetId id)
        {
            if (!Net.Active || id.IsNone) return;
            DespawnLocal(id, runDespawner: false); // the caller already removed/destroyed its object
            var msg = new ReplDespawn { Id = id };
            if (Net.IsHost) Net.Send(msg, Target.Others, Delivery.Reliable);
            else Net.Send(msg, Target.Host, Delivery.Reliable);
            ReplStats.Despawns.Add();
        }

        static partial void RequestSpawnImpl(ushort kind, ushort level, Vector3 localPos, Quaternion rot, Action<BitWriter> writeExtra)
        {
            var extra = WriteExtra(writeExtra, kind);
            if (!Net.Active)
            {
                // single player: just run the factory locally
                if (TryGetFactory(kind, out var f))
                    RunFactory(f, new SpawnInfo { Id = NetId.None, Kind = kind, Level = level, LocalPosition = localPos, Rotation = rot, Authority = NetConst.HostPeer }, extra);
                return;
            }
            if (Net.IsHost) { HostSpawn(Net.LocalPeer, kind, level, localPos, rot, extra); return; }
            Net.Send(new ReplSpawnRequest { Kind = kind, Level = level, LocalPos = localPos, Rot = rot, Extra = extra }, Target.Host, Delivery.Reliable);
        }

        // ---- handlers ----

        private static void OnSpawnMsg(ReplSpawn m, MessageContext ctx)
        {
            if (!Net.Active || m.Id.IsNone) return;
            if (Known(m.Id)) { CtLog.Debug($"Spawn {m.Id} kind {m.Kind} from {ctx.Sender}: already known here"); return; } // duplicate / replay of something we have
            if (Net.IsHost)
            {
                if (ctx.Sender == Net.LocalPeer || Net.GetPeer(ctx.Sender) == null) return;
                if (!m.Id.IsDynamic || m.Id.DynamicOwner != ctx.Sender) { CtLog.Warn($"Spawn {m.Id} from peer {ctx.Sender} rejected: id not owned by sender"); return; }
                if (m.Authority != NetConst.HostPeer && m.Authority != ctx.Sender) m.Authority = NetConst.HostPeer;
                m.Epoch = 0;
                Materialize(m);
                Replicator.SendToClients(in m, ctx.Sender, Delivery.Reliable);
            }
            else
            {
                if (!ctx.FromHost) return;
                Materialize(m);
            }
        }

        private static void OnDespawnMsg(ReplDespawn m, MessageContext ctx)
        {
            if (!Net.Active || m.Id.IsNone) return;
            if (Net.IsHost)
            {
                if (ctx.Sender == Net.LocalPeer || Net.GetPeer(ctx.Sender) == null) return;
                bool allowed = (m.Id.IsDynamic && m.Id.DynamicOwner == ctx.Sender)
                               || (Replicator.TryGet(m.Id, out var o) && o.Authority == ctx.Sender);
                if (!allowed) { CtLog.Warn($"Despawn {m.Id} from peer {ctx.Sender} rejected: not its object"); return; }
                DespawnLocal(m.Id, runDespawner: true);
                Replicator.SendToClients(in m, ctx.Sender, Delivery.Reliable);
            }
            else
            {
                if (!ctx.FromHost) return;
                DespawnLocal(m.Id, runDespawner: true);
            }
        }

        private static void OnSpawnRequest(ReplSpawnRequest m, MessageContext ctx)
        {
            if (!Net.IsHost || ctx.Sender == Net.LocalPeer || Net.GetPeer(ctx.Sender) == null) return;
            HostSpawn(ctx.Sender, m.Kind, m.Level, m.LocalPos, m.Rot, m.Extra ?? Array.Empty<byte>());
        }

        // ---- internals ----

        private static NetId HostSpawn(byte requester, ushort kind, ushort level, Vector3 localPos, Quaternion rot, byte[] extra)
        {
            if (!TryGetFactory(kind, out var f)) { CtLog.Warn($"RequestSpawn from {requester}: no factory for kind {kind}"); return NetId.None; }
            if (level != LevelSpace.NoLevel && !LevelSpace.TryGetLevel(level, out _)) { CtLog.Warn($"RequestSpawn from {requester}: level {level} not loaded on host"); return NetId.None; }
            var id = Replicator.AllocateDynamicId();
            Replicator.NoteDynamicId(id);
            var info = new SpawnInfo { Id = id, Kind = kind, Level = level, LocalPosition = localPos, Rotation = rot, Authority = NetConst.HostPeer };
            GameObject go;
            CurrentRequester = requester;
            try { go = RunFactory(f, info, extra); }
            finally { CurrentRequester = NetConst.InvalidPeer; }
            if (go == null) { CtLog.Debug($"RequestSpawn kind {kind} from {requester} refused by factory"); return NetId.None; }
            var no = FindNetObject(go);
            if (no != null && !no.IsRegistered) Replicator.Register(no, id, NetConst.HostPeer);
            _live[id] = new Live { Info = info, Extra = extra, Instance = go, Obj = no };
            Net.Send(ToMsg(info, extra, Replicator.AuthorityEpoch(id)), Target.Others, Delivery.Reliable);
            ReplStats.Spawns.Add();
            return id;
        }

        /// <summary>Creates the local copy of a remote spawn (or queues it until its level is loaded).</summary>
        private static void Materialize(in ReplSpawn m)
        {
            if (m.Level != LevelSpace.NoLevel && !LevelSpace.TryGetLevel(m.Level, out _)) { Enqueue(m); return; }
            if (!TryGetFactory(m.Kind, out var f)) { CtLog.Warn($"Spawn {m.Id}: no factory for kind {m.Kind}"); return; }
            Replicator.ApplyAuthorityRecord(m.Id, m.Authority, m.Epoch, force: false); // before Register picks it up
            var info = m.Info;
            var go = RunFactory(f, info, m.Extra);
            if (go == null) { CtLog.Warn($"Spawn {m.Id} kind {m.Kind} refused by factory"); return; }
            var no = FindNetObject(go);
            if (no != null)
            {
                if (!no.IsRegistered) Replicator.Register(no, m.Id, m.Authority);
                else if (no.Id != m.Id) CtLog.Warn($"Spawn {m.Id}: factory registered its object as {no.Id}");
            }
            _live[m.Id] = new Live { Info = info, Extra = m.Extra ?? Array.Empty<byte>(), Instance = go, Obj = no };
            CtLog.Debug($"Spawn {m.Id} kind {m.Kind}: {go.name} (level {m.Level}, auth {m.Authority}, active {go.activeInHierarchy})");
        }

        private static GameObject RunFactory(SpawnFactory f, SpawnInfo info, byte[] extra)
        {
            _materializing++;
            try
            {
                using (Net.Suppress()) return f(in info, new BitReader(extra ?? Array.Empty<byte>()));
            }
            catch (Exception e) { CtLog.Error($"Spawn factory for kind {info.Kind} ({info.Id}) failed", e); return null; }
            finally { _materializing--; }
        }

        private static void DespawnLocal(NetId id, bool runDespawner)
        {
            RemoveQueued(id);
            Replicator.DropPending(id);
            NetObject obj = null; GameObject go = null; ushort kind = 0; bool known = false;
            if (_live.TryGetValue(id, out var l))
            {
                _live.Remove(id);
                obj = l.Obj; go = l.Instance; kind = l.Info.Kind; known = true;
            }
            if (obj == null && Replicator.TryGet(id, out var o)) { obj = o; if (go == null) go = o.gameObject; }
            CtLog.Debug($"Despawn {id}: {(go != null ? go.name : "no object")}{(runDespawner ? "" : " (forget only)")}");
            if (obj != null && obj.IsRegistered) Replicator.Unregister(obj);
            if (!runDespawner || go == null) return;
            // central guard: a despawn (live, resync replay, level forget) never destroys what the local player carries
            if (KeepOnDespawn != null && KeepOnDespawn(go)) { KeptOnDespawn++; CtLog.Info($"Despawn {id}: {go.name} is the local player's (inventory), kept"); return; }
            var despawn = known ? GetDespawner(kind) : (g => { if (g != null) UnityEngine.Object.Destroy(g); });
            using (Net.Suppress())
            {
                try { despawn(go); }
                catch (Exception e) { CtLog.Error($"Despawner for kind {kind} ({id}) failed", e); }
            }
        }

        private static bool Known(NetId id)
        {
            if (_live.ContainsKey(id) || Replicator.TryGet(id, out _)) return true;
            for (int i = 0; i < _queue.Count; i++) if (_queue[i].Msg.Id == id) return true;
            return false;
        }

        private static void Enqueue(in ReplSpawn m)
        {
            if (_queue.Count >= ReplConfig.MaxQueuedSpawns)
            {
                CtLog.Warn($"Spawn queue full; dropping {_queue[0].Msg.Id}");
                _queue.RemoveAt(0);
            }
            _queue.Add(new Queued { Msg = m, Arrival = Net.Time });
            CtLog.Debug($"Spawn {m.Id} queued until level {m.Level} loads");
        }

        private static void RemoveQueued(NetId id) => _queue.RemoveAll(q => q.Msg.Id == id);

        /// <summary>Per frame: materialize queued spawns whose level arrived, drop expired ones.</summary>
        internal static void Tick(double now)
        {
            for (int i = 0; i < _queue.Count;)
            {
                var q = _queue[i];
                if (now - q.Arrival > ReplConfig.SpawnQueueTtl || now < q.Arrival - 60)
                {
                    _queue.RemoveAt(i);
                    CtLog.Debug($"Queued spawn {q.Msg.Id} expired (level {q.Msg.Level} never loaded)");
                    continue;
                }
                if (LevelSpace.TryGetLevel(q.Msg.Level, out _))
                {
                    _queue.RemoveAt(i);
                    if (!Known(q.Msg.Id)) Materialize(q.Msg);
                    continue;
                }
                i++;
            }
        }

        internal static void DropQueuedForLevel(ushort level)
        {
            int n = _queue.RemoveAll(q => q.Msg.Level == level);
            if (n > 0) CtLog.Debug($"Dropped {n} queued spawns of forgotten level {level}");
        }

        /// <summary>Forgets live entries whose object was destroyed without a Despawn (silently).</summary>
        internal static void Housekeeping()
        {
            _tmpIds.Clear();
            foreach (var kv in _live) if (kv.Value.Instance == null) _tmpIds.Add(kv.Key);
            foreach (var id in _tmpIds) _live.Remove(id);
        }

        /// <summary>Host: resend every live spawn (current transform) to a joining peer. Returns the count.</summary>
        internal static int ReplayTo(byte peer)
        {
            Housekeeping();
            int n = 0;
            foreach (var kv in _live)
            {
                var l = kv.Value;
                var info = l.Info;
                if (l.Instance != null) Locate(l.Instance.transform, out info.Level, out info.LocalPosition, out info.Rotation);
                if (l.Obj != null) info.Authority = l.Obj.Authority;
                Net.Send(ToMsg(info, l.Extra, Replicator.AuthorityEpoch(kv.Key)), Target.ToPeer(peer), Delivery.Reliable);
                n++;
            }
            return n;
        }

        internal static void ResetState() { _live.Clear(); _queue.Clear(); _materializing = 0; }

        internal static void ResetScene() { Housekeeping(); _queue.Clear(); }

        private static void Locate(Transform tr, out ushort level, out Vector3 local, out Quaternion rot)
        {
            level = LevelSpace.LevelOf(tr);
            if (level != LevelSpace.NoLevel) local = LevelSpace.ToLocal(level, tr.position);
            else level = LevelSpace.ToLocal(tr.position, out local);
            rot = LevelSpace.RotToLocal(level, tr.rotation);
        }

        private static byte[] WriteExtra(Action<BitWriter> write, ushort kind)
        {
            if (write == null) return Array.Empty<byte>();
            var w = new BitWriter(64);
            try { write(w); }
            catch (Exception e) { CtLog.Error($"Spawn extra writer for kind {kind} failed", e); return Array.Empty<byte>(); }
            if (w.ByteLength > ReplLimits.MaxExtraBytes) { CtLog.Error($"Spawn extra for kind {kind} is {w.ByteLength} bytes (max {ReplLimits.MaxExtraBytes})"); return Array.Empty<byte>(); }
            return w.ToArray();
        }

        private static ReplSpawn ToMsg(in SpawnInfo info, byte[] extra, ushort epoch) => new ReplSpawn
        {
            Id = info.Id, Kind = info.Kind, Level = info.Level, LocalPos = info.LocalPosition, Rot = info.Rotation,
            Authority = info.Authority, Epoch = epoch, Extra = extra ?? Array.Empty<byte>(),
        };

        private static NetObject FindNetObject(GameObject go)
        {
            if (go == null) return null;
            var n = go.GetComponent<NetObject>();
            if (n == null) n = go.GetComponentInChildren<NetObject>(true);
            return n;
        }
    }
}
