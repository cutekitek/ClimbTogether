using System;
using System.Collections.Generic;

namespace ClimbTogether.Networking
{
    /// <summary>
    /// JoinSync implementation. Host → joiner, all reliable and ordered:
    /// <list type="number">
    /// <item><c>ReplJoinChunk</c>s: provider stream { count, (key, blob)* } split into ≤16 KB chunks with a transfer id.</item>
    /// <item><c>ReplSpawn</c> replay of every live dynamic spawn.</item>
    /// <item><c>ReplStateBatch</c>es: authority + full state of every registered object (becomes that peer's baseline).</item>
    /// <item><c>ReplJoinDone</c>: the client sets <see cref="IsSynced"/> and raises <see cref="Completed"/>.</item>
    /// </list>
    /// Each provider blob is length-prefixed, so a provider that throws (on either side) cannot break the others.
    /// </summary>
    public static partial class JoinSync
    {
        private const int MaxKeyBytes = 256;
        private const int MaxProviders = 4096;

        private static uint _transferCounter;
        private static readonly ChunkAssembler _assembler = new ChunkAssembler();
        private static uint _currentTransfer;
        private static bool _haveTransfer, _providersApplied;

        /// <summary>Client: a join sync (or resync) transfer is being received.</summary>
        public static bool IsReceiving => _haveTransfer && !IsSynced;

        internal static void InitHandlers()
        {
            Net.On<ReplJoinChunk>(OnChunk);
            Net.On<ReplJoinDone>(OnDone);
        }

        internal static void ResetSession()
        {
            IsSynced = false;
            _assembler.Reset();
            _haveTransfer = false; _providersApplied = false;
        }

        static partial void SendToImpl(byte peer)
        {
            if (!Net.IsHost) { CtLog.Warn("JoinSync.SendTo is host-only"); return; }
            if (peer == Net.LocalPeer || Net.GetPeer(peer) == null) { CtLog.Warn($"JoinSync.SendTo: peer {peer} is not connected"); return; }

            uint tid = ++_transferCounter;
            byte[] blob = WriteProviders();
            var chunks = Chunker.Split(blob, ReplLimits.MaxChunk);
            if (chunks.Count > ushort.MaxValue) { CtLog.Error($"JoinSync: provider data too large ({blob.Length} B)"); return; }
            for (int i = 0; i < chunks.Count; i++)
                Net.Send(new ReplJoinChunk { Transfer = tid, Index = (ushort)i, Count = (ushort)chunks.Count, Data = chunks[i] }, Target.ToPeer(peer), Delivery.Reliable);

            int spawns = NetSpawner.ReplayTo(peer);
            int states = Replicator.SendFullStateTo(peer);
            Net.Send(new ReplJoinDone { Transfer = tid, Spawns = (uint)spawns, States = (uint)states }, Target.ToPeer(peer), Delivery.Reliable);
            CtLog.Info($"JoinSync -> peer {peer}: transfer {tid}, {_providers.Count} providers ({blob.Length} B in {chunks.Count} chunks), {spawns} spawns, {states} states");
        }

        private static byte[] WriteProviders()
        {
            var list = new List<Provider>(_providers);
            var w = new BitWriter(4096);
            var tmp = new BitWriter(1024);
            w.WriteVarUInt((uint)list.Count);
            foreach (var p in list)
            {
                tmp.Reset();
                try { p.Write?.Invoke(tmp); }
                catch (Exception e) { CtLog.Error($"JoinSync provider '{p.Key}' Write failed", e); tmp.Reset(); }
                w.WriteString(p.Key ?? string.Empty, MaxKeyBytes);
                w.WriteBlob(tmp.Segment);
            }
            return w.ToArray();
        }

        private static void OnChunk(ReplJoinChunk m, MessageContext ctx)
        {
            if (!Net.IsClient || !ctx.FromHost) return;
            var res = _assembler.Add(m.Transfer, m.Index, m.Count, m.Data, out var blob);
            switch (res)
            {
                case ChunkAssembler.Result.Accepted:
                case ChunkAssembler.Result.Complete:
                    if (!_haveTransfer || _currentTransfer != m.Transfer)
                    {
                        _currentTransfer = m.Transfer; _haveTransfer = true; _providersApplied = false;
                        IsSynced = false;
                        CtLog.Info($"JoinSync: receiving transfer {m.Transfer} ({m.Count} chunks)");
                    }
                    if (res == ChunkAssembler.Result.Complete) { ApplyProviders(blob); _providersApplied = true; }
                    break;
                case ChunkAssembler.Result.Rejected:
                    CtLog.Warn($"JoinSync: rejected chunk {m.Index}/{m.Count} of transfer {m.Transfer}");
                    break;
            }
        }

        private static void ApplyProviders(byte[] blob)
        {
            var r = new BitReader(blob);
            uint n = r.ReadVarUInt();
            if (r.Overflow || n > MaxProviders) { CtLog.Error("JoinSync: corrupt provider stream"); return; }
            for (uint i = 0; i < n; i++)
            {
                string key = r.ReadString(MaxKeyBytes);
                byte[] data = r.ReadBlob();
                if (r.Overflow) { CtLog.Error($"JoinSync: provider stream truncated at #{i}"); return; }
                Provider p = null;
                for (int k = 0; k < _providers.Count; k++) if (_providers[k].Key == key) { p = _providers[k]; break; }
                if (p == null) { CtLog.Warn($"JoinSync: no local provider '{key}' ({data.Length} B skipped)"); continue; }
                if (p.Read == null) continue;
                try
                {
                    using (Net.Suppress()) p.Read(new BitReader(data));
                }
                catch (Exception e) { CtLog.Error($"JoinSync provider '{key}' Read failed", e); }
            }
        }

        private static void OnDone(ReplJoinDone m, MessageContext ctx)
        {
            if (!Net.IsClient || !ctx.FromHost) return;
            if (!_providersApplied || m.Transfer != _currentTransfer)
                CtLog.Warn($"JoinSync: done for transfer {m.Transfer} but provider data of that transfer was not applied");
            IsSynced = true;
            CtLog.Info($"JoinSync complete: transfer {m.Transfer}, {m.Spawns} spawns, {m.States} states");
            RaiseCompleted();
        }
    }
}
