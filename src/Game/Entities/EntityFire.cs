using System;
using ClimbTogether.Networking;
using HarmonyLib;

namespace ClimbTogether.Game.Entities
{
    [NetMessage(MsgIds.EntitiesBase + 54, RateLimit = 60)]
    public struct EntityFireMsg : INetMessage
    {
        public NetId Id;
        public void Write(BitWriter w) => w.WriteNetId(Id);
        public void Read(BitReader r) => Id = r.ReadNetId();
    }

    [HarmonyPatch(typeof(GameEntity), "PlayFireEffect")]
    internal static class EntityFire
    {
        private static readonly Action<GameEntity> Play = AccessTools.MethodDelegate<Action<GameEntity>>(AccessTools.Method(typeof(GameEntity), "PlayFireEffect"));
        private static bool _relayed;

        private static bool Prefix(GameEntity __instance)
        {
            if (!Net.Active || _relayed) return true;
            var net = EntityNet.Of(__instance);
            return net == null || net.HasAuthority;
        }

        private static void Postfix(GameEntity __instance)
        {
            if (!Net.Active) return;
            var net = EntityNet.Of(__instance);
            if (net == null || !net.HasAuthority || !net.IsWired || !EntitySounds.AnyoneNear(net)) return;
            Net.Send(new EntityFireMsg { Id = net.WireId }, Target.Others, Delivery.Unreliable);
        }

        internal static void OnMessage(EntityFireMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal) return;
            var net = EntityNet.Resolve(m.Id);
            if (net == null || net.HasAuthority || net.Entity == null || ctx.Sender != net.WireAuthority || !net.Entity.gameObject.activeInHierarchy) return;
            _relayed = true;
            try { Play(net.Entity); }
            catch (Exception e) { CtLog.Debug($"[Entities] fire on {net.name}: {e.Message}"); }
            finally { _relayed = false; }
        }
    }
}
