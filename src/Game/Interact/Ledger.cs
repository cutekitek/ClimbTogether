using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    public enum LedgerKind : byte { ItemTaken = 0, HandholdBroken = 1, PropKilled = 2 }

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

        public static void Record(NetId id, LedgerKind kind)
        {
            if (!Net.IsHost || !id.IsStatic) return;
            _entries[id] = kind;
        }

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
}
