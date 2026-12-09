using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    [NetMessage(MsgIds.InteractBase + 34, HostOnly = true)]
    public struct BazaarSold : INetMessage
    {
        public List<NetId> Ids;
        public void Write(BitWriter w)
        {
            int n = Ids != null ? Math.Min(Ids.Count, 64) : 0;
            w.WriteVarUInt((uint)n);
            for (int i = 0; i < n; i++) Ids[i].Write(w);
        }
        public void Read(BitReader r)
        {
            Ids = new List<NetId>();
            uint n = r.ReadVarUInt();
            if (n > 64) { r.MarkOverflow(); return; }
            for (uint i = 0; i < n && !r.Overflow; i++) Ids.Add(NetId.Read(r));
        }
    }

    public static class BazaarSales
    {
        private static readonly AccessTools.FieldRef<ENV_Barterer, int> Value = AccessTools.FieldRefAccess<ENV_Barterer, int>("currentValue");
        private static readonly HashSet<NetId> _sold = new HashSet<NetId>();
        private static readonly HashSet<NetId> _pending = new HashSet<NetId>();
        public static int Sales, Applied;
        private const int MaxPerMsg = 64;

        internal static void Init()
        {
            Net.On<BazaarSold>(OnSold);
            JoinSync.Register("bazaarsales", 35, WriteJoin, ReadJoin);
        }

        private static void WriteJoin(BitWriter w)
        {
            var ids = new List<NetId>(_sold);
            int chunks = (ids.Count + MaxPerMsg - 1) / MaxPerMsg;
            w.WriteVarUInt((uint)chunks);
            for (int i = 0; i < chunks; i++)
            {
                int start = i * MaxPerMsg;
                new BazaarSold { Ids = ids.GetRange(start, Math.Min(MaxPerMsg, ids.Count - start)) }.Write(w);
            }
        }

        private static void ReadJoin(BitReader r)
        {
            uint chunks = r.ReadVarUInt();
            if (chunks > 1024) { r.MarkOverflow(); return; }
            for (uint i = 0; i < chunks && !r.Overflow; i++)
            {
                var m = default(BazaarSold);
                m.Read(r);
                if (r.Overflow || m.Ids == null) return;
                foreach (var id in m.Ids) _pending.Add(id);
            }
            Tick();
        }

        internal static void Reset() { _sold.Clear(); _pending.Clear(); _payments.Clear(); _lastPayments = null; }

        private static readonly List<(Item_Object io, float at)> _payments = new List<(Item_Object, float)>();
        private static List<Item_Object> _lastPayments;

        internal static List<NetId> BeforePurchase(ENV_Barterer b)
        {
            _lastPayments = null;
            if (!Net.IsHost || b == null) return null;
            var forSale = new List<NetId>();
            var pay = new List<Item_Object>();
            var sb = new System.Text.StringBuilder();
            foreach (var io in b.itemsInZone)
            {
                if (io == null || io.itemData == null) continue;
                bool sale = io.itemData.HasTag("unpurchased");
                sb.Append($"{io.itemData.prefabName}(worth {io.itemData.worth}{(sale ? " for sale" : "")}) ");
                var ni = io.GetComponent<NetItem>();
                if (sale && ni != null && ni.IsRegistered) forSale.Add(ni.Id);
                if (!sale) pay.Add(io);
            }
            _lastPayments = pay;
            CtLog.Info($"[Bazaar] purchase tried on the host: value {Value(b)}, counter: {sb}");
            return forSale;
        }

        internal static void AfterPurchase(List<NetId> forSale)
        {
            var payments = _lastPayments;
            _lastPayments = null;
            if (forSale == null || forSale.Count == 0) return;
            var sold = new List<NetId>();
            foreach (var id in forSale)
            {
                var ni = Replicator.TryGet(id, out var o) ? o as NetItem : null;
                if (ni != null && ni.ItemObject != null && ni.ItemObject.itemData != null && !ni.ItemObject.itemData.HasTag("unpurchased")) sold.Add(id);
            }
            if (sold.Count == 0) return;
            if (payments != null)
                foreach (var io in payments)
                {
                    if (io == null) continue;
                    io.canPickup = false;
                    _payments.Add((io, Time.time + 4f));
                }
            foreach (var id in sold) _sold.Add(id);
            Sales++;
            CtLog.Info($"[Bazaar] sold {sold.Count} item(s): {string.Join(", ", sold)}");
            Net.Send(new BazaarSold { Ids = sold }, Target.Others);
        }

        internal static void SendTo(byte peer)
        {
            if (!Net.IsHost || _sold.Count == 0) return;
            var ids = new List<NetId>(_sold);
            for (int i = 0; i < ids.Count; i += MaxPerMsg)
                Net.Send(new BazaarSold { Ids = ids.GetRange(i, Math.Min(MaxPerMsg, ids.Count - i)) }, Target.ToPeer(peer));
        }

        private static void OnSold(BazaarSold m, MessageContext ctx)
        {
            if (!ctx.FromHost || ctx.IsLocal || m.Ids == null) return;
            foreach (var id in m.Ids) _pending.Add(id);
            Tick();
        }

        internal static void Tick()
        {
            for (int i = _payments.Count - 1; i >= 0; i--)
            {
                var (io, at) = _payments[i];
                if (io == null || io.itemData == null || io.itemData.inventory != null) { _payments.RemoveAt(i); continue; }
                if (Time.time < at) continue;
                _payments.RemoveAt(i);
                CtLog.Info($"[Bazaar] trader takes the payment {io.itemData.prefabName}");
                try { io.itemData.Destroy(); } catch (Exception e) { CtLog.Warn("[Bazaar] payment: " + e.Message); }
            }
            if (_pending.Count == 0) return;
            List<NetId> done = null;
            foreach (var id in _pending)
            {
                var ni = Replicator.TryGet(id, out var o) ? o as NetItem : null;
                if (ni == null || ni.ItemObject == null || ni.ItemObject.itemData == null) continue;
                var data = ni.ItemObject.itemData;
                data.itemTags?.Remove("unpurchased");
                ni.ItemObject.GetTagger()?.RemoveTag("ItemLocked");
                Applied++;
                (done ?? (done = new List<NetId>())).Add(id);
            }
            if (done != null) foreach (var id in done) _pending.Remove(id);
        }

        public static string Describe() => $"bazaar sales={Sales} sold={_sold.Count} applied={Applied} pending={_pending.Count}";
    }

    [HarmonyPatch(typeof(ENV_Barterer), nameof(ENV_Barterer.TryPurchase))]
    internal static class Patch_ENV_Barterer_TryPurchase_Sales
    {
        private static void Prefix(ENV_Barterer __instance, out List<NetId> __state) => __state = BazaarSales.BeforePurchase(__instance);
        private static void Postfix(List<NetId> __state) { try { BazaarSales.AfterPurchase(__state); } catch (Exception e) { CtLog.Error("[Bazaar] sale", e); } }
    }
}
