using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    internal sealed class LevelKeyed<T>
    {
        public readonly Dictionary<NetId, T> Map = new Dictionary<NetId, T>();

        public int Count => Map.Count;
        public T this[NetId id] { set => Map[id] = value; }
        public bool TryGet(NetId id, out T value) => Map.TryGetValue(id, out value);
        public bool Remove(NetId id) => Map.Remove(id);
        public void Clear() => Map.Clear();

        public IEnumerable<KeyValuePair<NetId, T>> InLevel(ushort level)
        {
            ushort key = NetId.LevelInstanceKey(level);
            foreach (var kv in Map) if (kv.Key.LevelInstance == key) yield return kv;
        }

        public void ForgetLevel(ushort level, Action<NetId> also = null)
        {
            ushort key = NetId.LevelInstanceKey(level);
            List<NetId> rm = null;
            foreach (var id in Map.Keys) if (id.LevelInstance == key) (rm ?? (rm = new List<NetId>())).Add(id);
            if (rm == null) return;
            foreach (var id in rm) { Map.Remove(id); also?.Invoke(id); }
        }
    }

    internal sealed class PendingStates<T>
    {
        private readonly LevelKeyed<T> _pending = new LevelKeyed<T>();
        private readonly string _tag;
        private readonly Action<NetId, T, Transform> _apply;

        public PendingStates(string tag, Action<NetId, T, Transform> apply) { _tag = tag; _apply = apply; }

        public int Count => _pending.Count;
        public void Clear() => _pending.Clear();
        public void ForgetLevel(ushort level) => _pending.ForgetLevel(level);

        public void Add(NetId id, T value) => _pending[id] = value;

        public void Receive(NetId id, T value) { _pending[id] = value; ApplyResolvable(); }

        public void ApplyResolvable()
        {
            if (_pending.Count == 0) return;
            List<NetId> done = null;
            foreach (var kv in _pending.Map)
            {
                if (!StaticIds.TryResolve(kv.Key, out var t) || t == null) continue;
                try { _apply(kv.Key, kv.Value, t); }
                catch (Exception e) { CtLog.Warn($"[{_tag}] apply {kv.Key}: {e.Message}"); }
                (done ?? (done = new List<NetId>())).Add(kv.Key);
            }
            if (done != null) foreach (var id in done) _pending.Remove(id);
        }
    }

    internal static class LevelStates
    {
        public static void Init()
        {
            Net.On<LevelStateRequest>(OnRequest);
            JoinSync.Register("interact", 30, WriteJoin, ReadJoin);
        }

        public static void OnLevelIndexed(ushort level)
        {
            if (Net.IsClient) Net.Send(new LevelStateRequest { Level = level }, Target.Host);
        }

        private static void OnRequest(LevelStateRequest m, MessageContext ctx)
        {
            if (!Net.IsHost || ctx.IsLocal) return;
            Devices.QueueLevel(ctx.Sender, m.Level);
            WorldStates.SendLevel(ctx.Sender, m.Level);
            Bazaar.SendLevel(ctx.Sender, m.Level);
        }

        private static void WriteJoin(BitWriter w)
        {
            Ledger.WriteAll(w);
            Devices.WriteAllStates(w);
            WorldStates.WriteAll(w);
            Bazaar.WriteAll(w);
        }

        private static void ReadJoin(BitReader r)
        {
            Ledger.ReadAll(r);
            if (!r.Overflow) Devices.ReadAllStates(r);
            if (!r.Overflow) WorldStates.ReadAll(r);
            if (!r.Overflow) Bazaar.ReadAll(r);
            Ledger.ApplyResolvable();
        }
    }
}
