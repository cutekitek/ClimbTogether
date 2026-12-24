using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;

namespace ClimbTogether.Game.Entities
{
    [NetMessage(MsgIds.EntitiesBase + 50, RateLimit = 20)]
    public struct EntityHarvestedMsg : INetMessage
    {
        public NetId Id;
        public void Write(BitWriter w) { w.WriteNetId(Id); }
        public void Read(BitReader r) { Id = r.ReadNetId(); }
    }

    public static class Harvests
    {
        private const string Tag = "Harvested";

        public static int Sent, Applied;

        private static readonly HashSet<uint> _harvested = new HashSet<uint>();
        private static readonly HashSet<uint> _pending = new HashSet<uint>();

        internal static void Clear() { _harvested.Clear(); _pending.Clear(); }

        internal static void ForgetLevel(ushort level)
        {
            ushort key = NetId.LevelInstanceKey(level);
            _harvested.RemoveWhere(id => new NetId(id).LevelInstance == key);
        }

        internal static void WriteJoin(BitWriter w)
        {
            w.WriteVarUInt((uint)_harvested.Count);
            foreach (var id in _harvested) w.WriteVarUInt(id);
        }

        internal static void ReadJoin(BitReader r)
        {
            uint n = r.ReadVarUInt();
            if (n > 100000) { r.MarkOverflow(); return; }
            for (uint i = 0; i < n && !r.Overflow; i++)
            {
                var id = new NetId(r.ReadVarUInt());
                var net = EntityNet.Resolve(id);
                if (net != null) Apply(net);
                else _pending.Add(id.Value);
            }
        }

        internal static void OnRegistered(EntityNet net)
        {
            if (Net.IsHost || _pending.Count == 0 || net == null || !_pending.Remove(net.Id.Value)) return;
            Apply(net);
        }

        internal static bool IsHarvested(GameEntity ge)
        {
            var tagger = ge != null ? ge.GetTagger() : null;
            return tagger != null && tagger.HasTag(Tag);
        }

        internal static void OnTagged(HitEffectModule_AddTag module, GameEntity ge)
        {
            if (!Net.Active || Net.Suppressed || ge == null || module.tags == null || Array.IndexOf(module.tags, Tag) < 0) return;
            var net = EntityNet.Of(ge);
            if (net == null || !net.IsRegistered) return;
            if (Net.IsHost) _harvested.Add(net.Id.Value);
            Sent++;
            Net.Send(new EntityHarvestedMsg { Id = net.Id }, Target.Others, Delivery.Reliable);
            CtLog.Info($"[Entities] harvested {net.name} {net.Id}");
        }

        internal static void OnMessage(EntityHarvestedMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal) return;
            var net = EntityNet.Resolve(m.Id);
            if (net == null)
            {
                if (Net.IsClient && m.Id.IsStatic) _pending.Add(m.Id.Value);
                return;
            }
            if (Net.IsHost) _harvested.Add(m.Id.Value);
            Apply(net);
        }

        private static void Apply(EntityNet net)
        {
            var ge = net.Entity;
            if (ge == null || net.TakenLocally || IsHarvested(ge) || Interact.Items.IsInLocalInventory(ge.gameObject)) return;
            ge.GetTagger()?.AddTag(Tag);
            Applied++;
            CtLog.Info($"[Entities] {net.name} {net.Id} was harvested by another player");
            try { using (Net.Suppress()) ge.Gib(); }
            catch (Exception e) { CtLog.Warn($"[Entities] gib of {net.name} failed: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(HitEffectModule_AddTag), nameof(HitEffectModule_AddTag.OnHit))]
    internal static class HarvestPatch
    {
        private static void Prefix(HitEffectModule.Desc __0, out GameEntity __state)
        {
            __state = __0.target != null ? __0.target.GetComponent<GameEntity>() : null;
            if (Harvests.IsHarvested(__state)) __state = null;
        }

        private static void Postfix(HitEffectModule_AddTag __instance, GameEntity __state)
        {
            try { Harvests.OnTagged(__instance, __state); }
            catch (Exception e) { CtLog.Warn("[Entities] harvest: " + e.Message); }
        }
    }
}
