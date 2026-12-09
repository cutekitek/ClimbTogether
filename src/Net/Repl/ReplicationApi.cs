using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClimbTogether.Networking
{
    public static partial class Replicator
    {
        private static readonly Dictionary<NetId, NetObject> _objects = new Dictionary<NetId, NetObject>();
        private static uint _dynCounter;

        public static IReadOnlyDictionary<NetId, NetObject> Objects => _objects;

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

        public static NetId AllocateDynamicId() => NetId.Dynamic(Net.LocalPeer, ++_dynCounter);

        public static void ResetAll()
        {
            var all = new List<NetObject>(_objects.Values);
            _objects.Clear();
            _dynCounter = 0;
            foreach (var o in all)
            {
                if (o == null) continue;
                o.IsRegistered = false;
                try { o.OnNetUnregistered(); } catch (Exception e) { CtLog.Error("OnNetUnregistered " + o.name, e); }
            }
            OnReset();
        }

        static partial void OnRegistered(NetObject obj);
        static partial void OnUnregistered(NetObject obj);
        static partial void OnReset();

        public static void SetAuthority(NetId id, byte peer) { SetAuthorityImpl(id, peer); }
        static partial void SetAuthorityImpl(NetId id, byte peer);

        public static void RequestAuthority(NetId id) { RequestAuthorityImpl(id); }
        static partial void RequestAuthorityImpl(NetId id);

        public static void ReleaseAuthority(NetId id) { ReleaseAuthorityImpl(id); }
        static partial void ReleaseAuthorityImpl(NetId id);

        public static void Tick() { TickImpl(); }
        static partial void TickImpl();

        public static void MarkDirty(NetObject obj) { MarkDirtyImpl(obj); }
        static partial void MarkDirtyImpl(NetObject obj);
    }

    public struct SpawnInfo
    {
        public NetId Id;
        public ushort Kind;
        public ushort Level;
        public Vector3 LocalPosition;
        public Quaternion Rotation;
        public byte Authority;
    }

    public delegate GameObject SpawnFactory(in SpawnInfo info, BitReader extra);

    public static class SpawnKinds
    {
        public const ushort Entity = 1;
        public const ushort ItemObject = 2;
        public const ushort Prop = 4;
        public const ushort Piton = 5;
        public const ushort ArtifactHold = 6;
        public const ushort ProjectileHold = 7;
    }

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

        public static NetId Announce(ushort kind, GameObject instance, NetObject netObj, Action<BitWriter> writeExtra = null, byte authority = NetConst.HostPeer)
        {
            NetId id = NetId.None;
            AnnounceImpl(kind, instance, netObj, writeExtra, authority, ref id);
            return id;
        }
        static partial void AnnounceImpl(ushort kind, GameObject instance, NetObject netObj, Action<BitWriter> writeExtra, byte authority, ref NetId id);

        public static void Despawn(NetId id) { DespawnImpl(id); }
        static partial void DespawnImpl(NetId id);

        public static void RequestSpawn(ushort kind, ushort level, Vector3 localPos, Quaternion rot, Action<BitWriter> writeExtra = null)
        { RequestSpawnImpl(kind, level, localPos, rot, writeExtra); }
        static partial void RequestSpawnImpl(ushort kind, ushort level, Vector3 localPos, Quaternion rot, Action<BitWriter> writeExtra);
    }

    public static partial class JoinSync
    {
        public sealed class Provider
        {
            public string Key; public int Order;
            public Action<BitWriter> Write; public Action<BitReader> Read;
        }

        private static readonly List<Provider> _providers = new List<Provider>();

        public static void Register(string key, int order, Action<BitWriter> writeOnHost, Action<BitReader> readOnClient)
        {
            _providers.RemoveAll(p => p.Key == key);
            _providers.Add(new Provider { Key = key, Order = order, Write = writeOnHost, Read = readOnClient });
            _providers.Sort((a, b) => a.Order.CompareTo(b.Order));
        }

        public static event Action Completed;
        internal static void RaiseCompleted() { try { Completed?.Invoke(); } catch (Exception e) { CtLog.Error("JoinSync.Completed", e); } }

        public static bool IsSynced { get; internal set; }

        public static void SendTo(byte peer) { SendToImpl(peer); }
        static partial void SendToImpl(byte peer);
    }
}
