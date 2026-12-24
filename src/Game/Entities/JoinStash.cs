using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    internal static class JoinStash
    {
        private static byte[] _mass;

        internal static void Write(BitWriter w)
        {
            var ledger = EntityKills.StaticKillLedger.ToList();
            w.WriteVarUInt((uint)ledger.Count);
            foreach (var v in ledger) w.WriteVarUInt(v);
            var m = MassNet.Instance;
            bool has = m != null && m.Floor != null;
            w.WriteBool(has);
            if (has)
            {
                var tmp = new BitWriter(64);
                m.WriteJoin(tmp);
                w.WriteBlob(tmp.ToArray());
            }
            EntityPickups.WriteJoin(w);
            EggSacks.WriteJoin(w);
            MotherSync.WriteJoin(w);
            Harvests.WriteJoin(w);
        }

        internal static void Read(BitReader r)
        {
            uint n = r.ReadVarUInt();
            if (n > 100000) { r.MarkOverflow(); return; }
            for (uint i = 0; i < n && !r.Overflow; i++)
            {
                var id = new NetId(r.ReadVarUInt());
                if (!id.IsStatic) continue;
                EntityKills.StaticKillLedger.Add(id.Value);
                if (Replicator.TryGet(id, out var o) && o is EntityNet net) { if (net.Entity != null && !net.Entity.dead && !net.TakenLocally) EntityKills.ApplyRemoteKill(net, "", NetConst.InvalidPeer); }
                else EntityKills.PendingLedger.Add(id.Value);
            }
            if (r.ReadBool())
            {
                _mass = r.ReadBlob(4096);
                if (MassNet.Instance != null) ApplyMass(MassNet.Instance);
            }
            EntityPickups.ReadJoin(r);
            EggSacks.ReadJoin(r);
            MotherSync.ReadJoin(r);
            Harvests.ReadJoin(r);
        }

        internal static void ApplyMass(MassNet m)
        {
            if (_mass == null || m == null || !Net.IsClient) return;
            try { m.ReadJoin(new BitReader(_mass)); } catch (Exception e) { CtLog.Debug("[Entities] join mass: " + e.Message); }
            _mass = null;
        }

        internal static void Clear() { _mass = null; }
    }
}
