using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    public enum LedgerKind : byte { ItemTaken = 0, HandholdBroken = 1, PropKilled = 2 }

    /// <summary>
    /// Host ledger of permanent changes to static level objects (broken handholds, taken items, killed props) plus
    /// device states, sent to joiners (JoinSync "interact", order 30). Entries whose level is not loaded yet on the
    /// receiver are stashed and applied when the level is indexed.
    /// </summary>
    public static class Ledger
    {
        private static readonly Dictionary<NetId, LedgerKind> _entries = new Dictionary<NetId, LedgerKind>();
        private static readonly Dictionary<NetId, LedgerKind> _later = new Dictionary<NetId, LedgerKind>();

        public static int Count => _entries.Count;
        public static int Waiting => _later.Count;

        public static void Init()
        {
            JoinSync.Register("interact", 30, Write, Read);
        }

        public static void Reset() { _entries.Clear(); _later.Clear(); }

        /// <summary>Host: remember a permanent change to a static object.</summary>
        public static void Record(NetId id, LedgerKind kind)
        {
            if (!Net.IsHost || !id.IsStatic) return;
            _entries[id] = kind;
        }

        /// <summary>The object is not resolvable here yet: apply when its level is indexed.</summary>
        public static void ApplyLater(NetId id, LedgerKind kind)
        {
            if (id.IsStatic) _later[id] = kind;
        }

        public static void ForgetLevel(ushort level)
        {
            ushort key = NetId.LevelInstanceKey(level);
            Prune(_entries, key);
            Prune(_later, key);
        }

        private static void Prune(Dictionary<NetId, LedgerKind> d, ushort key)
        {
            List<NetId> rm = null;
            foreach (var id in d.Keys) if (id.LevelInstance == key) (rm ?? (rm = new List<NetId>())).Add(id);
            if (rm != null) foreach (var id in rm) d.Remove(id);
        }

        private static void Write(BitWriter w)
        {
            w.WriteVarUInt((uint)_entries.Count);
            foreach (var kv in _entries) { kv.Key.Write(w); w.WriteByte((byte)kv.Value); }
            Devices.WriteAllStates(w);
            WorldStates.WriteAll(w);
        }

        private static void Read(BitReader r)
        {
            uint n = r.ReadVarUInt();
            if (n > 100000) { CtLog.Warn("[Ledger] bad count " + n); return; }
            for (uint i = 0; i < n && !r.Overflow; i++)
            {
                var id = NetId.Read(r);
                var kind = (LedgerKind)r.ReadByte();
                if (!r.Overflow) _later[id] = kind;
            }
            Devices.ReadAllStates(r);
            if (!r.Overflow) WorldStates.ReadAll(r);
            ApplyResolvable();
        }

        /// <summary>Called when a level was indexed (and after join): apply what can be applied now.</summary>
        public static void ApplyResolvable()
        {
            if (_later.Count == 0) return;
            List<NetId> done = null;
            foreach (var kv in _later)
            {
                if (!StaticIds.TryResolve(kv.Key, out var t) || t == null) continue;
                try { Apply(kv.Key, kv.Value, t); } catch (Exception e) { CtLog.Warn("[Ledger] apply " + kv.Key + ": " + e.Message); }
                (done ?? (done = new List<NetId>())).Add(kv.Key);
            }
            if (done != null) foreach (var id in done) _later.Remove(id);
        }

        private static void Apply(NetId id, LedgerKind kind, Transform t)
        {
            using (Net.Suppress())
            {
                switch (kind)
                {
                    case LedgerKind.ItemTaken:
                        var no = t.GetComponent<NetObject>();
                        if (no != null && no.IsRegistered) Replicator.Unregister(no);
                        // the static id still resolves to the object after the local player took it: in a hand it is the
                        // inactive world object, in the bag / a pouch it IS the bag visual. A resync (ct_resync) or a
                        // late level index must never hide it (0.3.10: pocketed level items vanished from the bag).
                        if (Items.FixesOn && Items.IsInLocalInventory(t.gameObject)) { Items.ResyncKept++; CtLog.Info($"[Ledger] {id}: taken item {t.name} is in the local inventory, kept"); break; }
                        t.gameObject.SetActive(false);
                        break;
                    case LedgerKind.HandholdBroken:
                        Handholds.ApplyBrokenSilently(t);
                        break;
                    case LedgerKind.PropKilled:
                        if (Items.FixesOn && Items.IsInLocalInventory(t.gameObject)) { Items.ResyncKept++; break; }
                        var prop = t.GetComponent<CL_Prop>();
                        if (prop != null) prop.dead = true;
                        t.gameObject.SetActive(false);
                        break;
                }
            }
        }
    }

    /// <summary>Attaches NetObjects to replicated static level objects when a level is indexed.</summary>
    public static class StaticObjects
    {
        public static int Registered;

        public static void OnLevelIndexed(ushort level, Transform root)
        {
            if (root == null) return;
            int n = 0;
            foreach (var p in root.GetComponentsInChildren<CL_Prop>(true)) n += RegisterStatic(p.gameObject) ? 1 : 0;
            foreach (var io in root.GetComponentsInChildren<Item_Object>(true)) n += RegisterStatic(io.gameObject) ? 1 : 0;
            foreach (var d in root.GetComponentsInChildren<VEH_Driveable>(true)) n += RegisterStatic(d.gameObject) ? 1 : 0;
            foreach (var c in root.GetComponentsInChildren<VEH_Crane>(true)) n += RegisterStatic(c.gameObject) ? 1 : 0;
            Registered += n;
            CtLog.Debug($"[Interact] level {level}: {n} static net objects");
        }

        private static bool RegisterStatic(GameObject go)
        {
            if (!StaticIds.TryGet(go.transform, out var id) || !id.IsStatic) return false;
            return RegisterStatic(go, id);
        }

        public static bool RegisterStatic(GameObject go, NetId id)
        {
            // Some denizens (e.g. DEN_SlugGrub) are also CL_Props/items; AI entities belong to the Entities module.
            if (go.GetComponent<AIGameEntity>() != null) return false;
            if (Replicator.TryGet(id, out var already) && already != null) return false;
            NetObject no;
            if (go.GetComponent<VEH_Crane>() != null) no = go.GetComponent<NetCrane>() ?? go.AddComponent<NetCrane>();
            else no = Items.EnsureBody(go);
            if (no.IsRegistered) return false;
            Replicator.Register(no, id, NetConst.HostPeer);
            return no.IsRegistered;
        }
    }
}
