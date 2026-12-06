using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClimbTogether.Networking
{
    /// <summary>
    /// Object replication (state sync). CONTRACT ONLY in the scaffold; implemented in Net/Repl by the replication
    /// workstream. Game modules use exactly this surface.
    /// </summary>
    public static partial class Replicator
    {
        private static readonly Dictionary<NetId, NetObject> _objects = new Dictionary<NetId, NetObject>();
        private static uint _dynCounter;

        public static IReadOnlyDictionary<NetId, NetObject> Objects => _objects;

        /// <summary>
        /// Register an object under an id. Static ids: call on every peer once the level object exists.
        /// Dynamic ids: NetSpawner does this. If state for the id arrived before registration it is applied now.
        /// </summary>
        public static void Register(NetObject obj, NetId id, byte authority = NetConst.HostPeer)
        {
            if (obj == null || id.IsNone) return;
            if (_objects.TryGetValue(id, out var existing) && existing != null && existing != obj)
            {
                CtLog.Warn($"Duplicate {id}: {existing.name} vs {obj.name}; keeping the first");
                return;
            }
            obj.Id = id; obj.Authority = authority; obj.IsRegistered = true;
            _objects[id] = obj;
            OnRegistered(obj);
            try { obj.OnNetRegistered(); } catch (Exception e) { CtLog.Error("OnNetRegistered " + obj.name, e); }
        }

        public static void Unregister(NetObject obj)
        {
            if (obj == null || !obj.IsRegistered) return;
            if (_objects.TryGetValue(obj.Id, out var o) && o == obj) _objects.Remove(obj.Id);
            obj.IsRegistered = false;
            OnUnregistered(obj);
            try { obj.OnNetUnregistered(); } catch (Exception e) { CtLog.Error("OnNetUnregistered " + obj.name, e); }
        }

        public static bool TryGet(NetId id, out NetObject obj) => _objects.TryGetValue(id, out obj) && obj != null;

        public static T Get<T>(NetId id) where T : NetObject => TryGet(id, out var o) ? o as T : null;

        /// <summary>Allocates a fresh dynamic id owned by this peer.</summary>
        public static NetId AllocateDynamicId() => NetId.Dynamic(Net.LocalPeer, ++_dynCounter);

        /// <summary>Clears everything (session end / scene reload).</summary>
        public static void ResetAll()
        {
            foreach (var o in new List<NetObject>(_objects.Values)) if (o != null) o.IsRegistered = false;
            _objects.Clear();
            _dynCounter = 0;
            OnReset();
        }

        // ---- Implemented by the replication workstream (Net/Repl/Replicator.Impl.cs) ----
        static partial void OnRegistered(NetObject obj);
        static partial void OnUnregistered(NetObject obj);
        static partial void OnReset();

        /// <summary>Host: move authority to <paramref name="peer"/> and broadcast. Client: ignored (use RequestAuthority).</summary>
        public static void SetAuthority(NetId id, byte peer) { SetAuthorityImpl(id, peer); }
        static partial void SetAuthorityImpl(NetId id, byte peer);

        /// <summary>Client asks the host for authority (host checks NetObject.CanTransferAuthority). Result arrives as OnAuthorityChanged.</summary>
        public static void RequestAuthority(NetId id) { RequestAuthorityImpl(id); }
        static partial void RequestAuthorityImpl(NetId id);

        /// <summary>Give authority back to the host (e.g. prop settled after a throw).</summary>
        public static void ReleaseAuthority(NetId id) { ReleaseAuthorityImpl(id); }
        static partial void ReleaseAuthorityImpl(NetId id);

        /// <summary>Called by the plugin every frame (send cadence, buffers).</summary>
        public static void Tick() { TickImpl(); }
        static partial void TickImpl();

        /// <summary>Force a full state send of this object to everyone at the next tick (e.g. after a teleport).</summary>
        public static void MarkDirty(NetObject obj) { MarkDirtyImpl(obj); }
        static partial void MarkDirtyImpl(NetObject obj);
    }

    /// <summary>Data describing a dynamic spawn on the wire.</summary>
    public struct SpawnInfo
    {
        public NetId Id;
        public ushort Kind;
        public ushort Level;
        public Vector3 LocalPosition;
        public Quaternion Rotation;
        public byte Authority;
    }

    /// <summary>Creates the local copy of a spawned object on receivers. Return null to refuse (logged).</summary>
    public delegate GameObject SpawnFactory(in SpawnInfo info, BitReader extra);

    /// <summary>Spawn kind ids, one range per module.</summary>
    public static class SpawnKinds
    {
        public const ushort Entity = 1;        // GameEntity by entityPrefabID (Entities module)
        public const ushort ItemObject = 2;    // Item_Object by Item.prefabName (Interact module)
        public const ushort Projectile = 3;    // Projectile (Entities module)
        public const ushort Prop = 4;          // CL_Prop (Interact module)
        public const ushort Piton = 5;         // placed piton handhold (Players/Interact)
        public const ushort ArtifactHold = 6;  // handhold placed by an artifact (Remote marker; Interact/Artifacts)
        public const ushort ModuleBase = 100;  // module specific kinds from here
    }

    /// <summary>
    /// Dynamic object lifecycle (spawn/despawn) with host authority. CONTRACT ONLY in the scaffold.
    /// Live spawns are replayed to joining peers automatically.
    /// </summary>
    public static partial class NetSpawner
    {
        private static readonly Dictionary<ushort, SpawnFactory> _factories = new Dictionary<ushort, SpawnFactory>();
        private static readonly Dictionary<ushort, Action<GameObject>> _despawners = new Dictionary<ushort, Action<GameObject>>();

        public static void RegisterKind(ushort kind, SpawnFactory factory, Action<GameObject> despawn = null)
        {
            _factories[kind] = factory;
            if (despawn != null) _despawners[kind] = despawn;
        }

        internal static bool TryGetFactory(ushort kind, out SpawnFactory f) => _factories.TryGetValue(kind, out f);
        internal static Action<GameObject> GetDespawner(ushort kind) => _despawners.TryGetValue(kind, out var d) ? d : (go => { if (go != null) UnityEngine.Object.Destroy(go); });

        /// <summary>
        /// Authority side (normally host): announce an object that the game already instantiated locally.
        /// Allocates a dynamic id, registers <paramref name="netObj"/> (may be null for fire-and-forget spawns such as
        /// projectiles), and sends Spawn to everyone else with <paramref name="writeExtra"/> payload.
        /// Returns the id (NetId.None when not in a session).
        /// </summary>
        public static NetId Announce(ushort kind, GameObject instance, NetObject netObj, Action<BitWriter> writeExtra = null, byte authority = NetConst.HostPeer)
        {
            NetId id = NetId.None;
            AnnounceImpl(kind, instance, netObj, writeExtra, authority, ref id);
            return id;
        }
        static partial void AnnounceImpl(ushort kind, GameObject instance, NetObject netObj, Action<BitWriter> writeExtra, byte authority, ref NetId id);

        /// <summary>Authority side: the object is gone (killed, picked up, destroyed). Receivers run the kind's despawner.</summary>
        public static void Despawn(NetId id) { DespawnImpl(id); }
        static partial void DespawnImpl(NetId id);

        /// <summary>
        /// Client side: ask the host to spawn something on its behalf (e.g. player dropped an item). The host runs
        /// <paramref name="kind"/>'s factory itself, then announces. Returns immediately.
        /// </summary>
        public static void RequestSpawn(ushort kind, ushort level, Vector3 localPos, Quaternion rot, Action<BitWriter> writeExtra = null)
        { RequestSpawnImpl(kind, level, localPos, rot, writeExtra); }
        static partial void RequestSpawnImpl(ushort kind, ushort level, Vector3 localPos, Quaternion rot, Action<BitWriter> writeExtra);
    }

    /// <summary>
    /// Join-in-progress state providers. When a peer joins (and on resync), the host writes every provider's blob in
    /// <c>order</c> and the joiner reads them in the same order, before spawn replay and object state.
    /// Example: World(order 0) = session config + level chain; Flags(10); Economy(20); Ledger of destroyed statics(30).
    /// </summary>
    public static partial class JoinSync
    {
        public sealed class Provider
        {
            public string Key; public int Order;
            public Action<BitWriter> Write; public Action<BitReader> Read;
        }

        private static readonly List<Provider> _providers = new List<Provider>();
        public static IReadOnlyList<Provider> Providers => _providers;

        public static void Register(string key, int order, Action<BitWriter> writeOnHost, Action<BitReader> readOnClient)
        {
            _providers.RemoveAll(p => p.Key == key);
            _providers.Add(new Provider { Key = key, Order = order, Write = writeOnHost, Read = readOnClient });
            _providers.Sort((a, b) => a.Order.CompareTo(b.Order));
        }

        /// <summary>Raised on the client once every provider blob was applied and spawns/states were replayed.</summary>
        public static event Action Completed;
        internal static void RaiseCompleted() { try { Completed?.Invoke(); } catch (Exception e) { CtLog.Error("JoinSync.Completed", e); } }

        /// <summary>Client: true after the initial join sync finished.</summary>
        public static bool IsSynced { get; internal set; }

        /// <summary>Host: (re)send the full join state to a peer (also used for resync after a detected desync).</summary>
        public static void SendTo(byte peer) { SendToImpl(peer); }
        static partial void SendToImpl(byte peer);
    }
}
