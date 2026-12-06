using System;
using System.Collections.Generic;
using ClimbTogether.Game.Entities;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    public static class GlassHits
    {
        public const float MaxHitDistance = 60f;

        private static readonly Dictionary<int, NetId> _ids = new Dictionary<int, NetId>();
        public static int Sent, Applied, Rejected;

        public static void Init() => Net.On<GlassHitMsg>(OnMsg);
        public static void Reset() => _ids.Clear();

        private static bool TryGetId(FX_Glass g, out NetId id)
        {
            id = NetId.None;
            if (g == null) return false;
            int key = g.GetInstanceID();
            if (_ids.TryGetValue(key, out id)) return id.IsStatic;
            if (!StaticIds.TryGet(g.transform, out id) || !id.IsStatic) return false;
            if (g.GetComponentInParent<GameEntity>() != null) id = NetId.None;
            _ids[key] = id;
            return id.IsStatic;
        }

        internal static void BeforeDamage(FX_Glass g, Damageable.DamageInfo info)
        {
            if (!Net.Active || Breakables.Disabled || Net.Suppressed || g == null || info == null) return;
            var lp = ENT_Player.GetPlayer();
            bool own = lp != null && info.sourceEntity != null && info.sourceEntity == (GameEntity)lp;
            if (!own && !Explosions.ForwardingOwned) return;
            if (!TryGetId(g, out var id)) return;
            var msg = new GlassHitMsg { Hit = DamageWire.From(id, -1, info), Peer = Net.LocalPeer };
            Net.Send(msg, Net.IsHost ? Target.Others : Target.Host, Delivery.Reliable);
            Sent++;
        }

        private static void OnMsg(GlassHitMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal) return;
            var g = InteractScope.Resolve<FX_Glass>(m.Hit.Id);
            if (g == null) { Rejected++; return; }
            byte who = ctx.FromHost ? m.Peer : ctx.Sender;
            var p = PlayerRegistry.Get(who);
            if (Net.IsHost)
            {
                if (p == null || !p.Alive || !(m.Hit.Amount >= 0f) || m.Hit.Amount > 500f
                    || Vector3.Distance(p.Position, g.transform.position) > MaxHitDistance) { Rejected++; return; }
                m.Peer = ctx.Sender;
                Net.Send(m, Target.AllExcept(ctx.Sender), Delivery.Reliable);
            }
            else if (!ctx.FromHost) return;
            var info = DamageWire.ToInfo(m.Hit, p?.Entity);
            try
            {
                using (Net.Suppress()) g.Damage(info);
                Applied++;
            }
            catch (Exception e) { CtLog.Debug("[GlassHits] apply: " + e.Message); }
        }

        public static string Describe() => $"glass hits sent={Sent} applied={Applied} rejected={Rejected}";
    }

    [NetMessage(MsgIds.InteractBase + 7, RateLimit = 40)]
    public struct GlassHitMsg : INetMessage
    {
        public DamageRequestMsg Hit; public byte Peer;
        public void Write(BitWriter w) { Hit.Write(w); w.WriteByte(Peer); }
        public void Read(BitReader r) { Hit = default; Hit.Read(r); Peer = r.ReadByte(); }
    }

    [HarmonyPatch(typeof(FX_Glass), nameof(FX_Glass.Damage), new[] { typeof(Damageable.DamageInfo) })]
    internal static class Patch_FX_Glass_Damage
    {
        private static void Prefix(FX_Glass __instance, Damageable.DamageInfo __0)
        {
            try { GlassHits.BeforeDamage(__instance, __0); }
            catch (Exception e) { CtLog.Debug("[GlassHits] damage prefix: " + e.Message); }
        }
    }
}
