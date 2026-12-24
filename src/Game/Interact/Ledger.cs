using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    public enum LedgerKind : byte { ItemTaken = 0, HandholdBroken = 1, PropKilled = 2 }

    public static class Ledger
    {
        private static readonly LevelKeyed<LedgerKind> _entries = new LevelKeyed<LedgerKind>();
        private static readonly PendingStates<LedgerKind> _later = new PendingStates<LedgerKind>("Ledger", Apply);

        private const int MaxJoinEntries = 100000;
        public static int Count => _entries.Count;
        public static int Waiting => _later.Count;

        public static void Reset() { _entries.Clear(); _later.Clear(); }

        public static void Record(NetId id, LedgerKind kind)
        {
            if (!Net.IsHost || !id.IsStatic) return;
            _entries[id] = kind;
        }

        public static void ApplyLater(NetId id, LedgerKind kind)
        {
            if (id.IsStatic) _later.Add(id, kind);
        }

        public static void ForgetLevel(ushort level)
        {
            _entries.ForgetLevel(level);
            _later.ForgetLevel(level);
        }

        internal static void WriteAll(BitWriter w)
        {
            int n = Math.Min(_entries.Count, MaxJoinEntries);
            w.WriteVarUInt((uint)n);
            foreach (var kv in _entries.Map) { if (n-- <= 0) break; kv.Key.Write(w); w.WriteByte((byte)kv.Value); }
        }

        internal static void ReadAll(BitReader r)
        {
            uint n = r.ReadVarUInt();
            if (n > MaxJoinEntries) { CtLog.Warn("[Ledger] bad count " + n); r.MarkOverflow(); return; }
            for (uint i = 0; i < n && !r.Overflow; i++)
            {
                var id = NetId.Read(r);
                var kind = (LedgerKind)r.ReadByte();
                if (!r.Overflow) _later.Add(id, kind);
            }
        }

        public static void ApplyResolvable() => _later.ApplyResolvable();

        private static void Apply(NetId id, LedgerKind kind, Transform t)
        {
            using (Net.Suppress())
            {
                switch (kind)
                {
                    case LedgerKind.ItemTaken:
                        var no = t.GetComponent<NetObject>();
                        if (Items.IsReusedLocally(t.gameObject)) { Items.ResyncKept++; CtLog.Info($"[Ledger] {id}: taken item {t.name} is back in use here{(no != null && no.IsRegistered ? " as " + no.Id : "")}, kept"); break; }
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
