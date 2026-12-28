using System;
using System.Collections.Generic;
using System.Reflection;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    [NetMessage(MsgIds.EntitiesBase + 52, RateLimit = 60)]
    public struct EntityForceMsg : INetMessage
    {
        public const byte KindForce = 0, KindForceAt = 1, KindEffect = 2;
        public NetId Id;
        public byte Kind;
        public Vector3 Force;
        public ushort Level;
        public Vector3 LocalPos;
        public string Effect;
        public float Amount;

        public void Write(BitWriter w)
        {
            w.WriteNetId(Id); w.WriteByte(Kind);
            if (Kind == KindEffect) { w.WriteString(Effect, 16); w.WriteHalf(Amount); return; }
            w.WriteHalfVector3(Force);
            if (Kind == KindForceAt) { w.WriteVarUInt(Level); w.WritePos(LocalPos); }
        }

        public void Read(BitReader r)
        {
            Id = r.ReadNetId(); Kind = r.ReadByte();
            if (Kind == KindEffect) { Effect = r.ReadString(16); Amount = r.ReadHalf(); return; }
            Force = r.ReadHalfVector3();
            if (Kind == KindForceAt) { Level = (ushort)r.ReadVarUInt(); LocalPos = r.ReadPos(); }
        }
    }

    public static class EntityForce
    {
        private const float MaxForce = 5000f, MaxEffect = 60f;
        private static int _attacks;
        public static int Sent, Applied, Rejected;

        internal static bool Attacking => _attacks > 0 || Explosions.ForwardingOwned;

        internal static bool BeginAttack(bool here) { if (here) _attacks++; return here; }
        internal static void EndAttack(bool begun) { if (begun) _attacks--; }

        private static EntityNet Remote(GameEntity e)
        {
            if (!Net.Active || !Attacking) return null;
            var net = EntityNet.Of(e);
            return net != null && !net.HasAuthority && net.IsWired ? net : null;
        }

        private static bool Send(EntityNet net, EntityForceMsg m)
        {
            m.Id = net.WireId;
            Net.Send(m, Target.ToPeer(net.WireAuthority), Delivery.Reliable);
            Sent++;
            return false;
        }

        internal static bool Push(GameEntity e, Vector3 force)
        {
            var net = Remote(e);
            return net == null || Send(net, new EntityForceMsg { Kind = EntityForceMsg.KindForce, Force = Vector3.ClampMagnitude(force, MaxForce) });
        }

        internal static bool PushAt(GameEntity e, Vector3 force, Vector3 at)
        {
            var net = Remote(e);
            if (net == null) return true;
            var m = new EntityForceMsg { Kind = EntityForceMsg.KindForceAt, Force = Vector3.ClampMagnitude(force, MaxForce) };
            m.Level = LevelSpace.ToLocal(at, out m.LocalPos);
            return Send(net, m);
        }

        internal static bool Affect(GameEntity e, string effect, float amount)
        {
            var net = Remote(e);
            return net == null || Send(net, new EntityForceMsg { Kind = EntityForceMsg.KindEffect, Effect = effect ?? "", Amount = Mathf.Clamp(amount, 0f, MaxEffect) });
        }

        internal static void OnMessage(EntityForceMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal) return;
            var net = EntityNet.Resolve(m.Id);
            var sender = PlayerRegistry.Get(ctx.Sender);
            if (sender == null || net == null || !net.HasAuthority || net.Entity == null
                || !(Vector3.Distance(sender.Position, net.Entity.transform.position) <= EntityKills.MaxHitDistance)) { Rejected++; return; }
            try
            {
                if (m.Kind == EntityForceMsg.KindEffect)
                {
                    if (!Players.Finite.Ok(m.Amount)) { Rejected++; return; }
                    net.Entity.AddEffect(m.Effect ?? "", Mathf.Clamp(m.Amount, 0f, MaxEffect));
                }
                else
                {
                    if (m.Kind > EntityForceMsg.KindForceAt || !Players.Finite.Ok(m.Force)) { Rejected++; return; }
                    var force = Vector3.ClampMagnitude(m.Force, MaxForce);
                    if (m.Kind == EntityForceMsg.KindForceAt && Players.Finite.Ok(m.LocalPos) && LevelSpace.TryToWorld(m.Level, m.LocalPos, out var at))
                        net.Entity.AddForceAtPosition(force, at);
                    else net.Entity.AddForce(force);
                }
                Applied++;
            }
            catch (Exception e) { CtLog.Warn($"[Entities] pushing {net.name}: {e.Message}"); }
        }

        internal static IEnumerable<MethodBase> Overrides(string name, params Type[] args)
        {
            yield return AccessTools.Method(typeof(GameEntity), name, args);
            foreach (var t in EntityFamilies.ReplicatedAiTypes())
            {
                var m = EntityFamilies.Declared(t, name, args);
                if (m != null) yield return m;
            }
        }
    }

    [HarmonyPatch]
    internal static class EntityPushPatch
    {
        private static IEnumerable<MethodBase> TargetMethods() => EntityForce.Overrides(nameof(GameEntity.AddForce), typeof(Vector3), typeof(string));
        private static bool Prefix(GameEntity __instance, Vector3 __0) => EntityForce.Push(__instance, __0);
    }

    [HarmonyPatch]
    internal static class EntityPushAtPatch
    {
        private static IEnumerable<MethodBase> TargetMethods() => EntityForce.Overrides(nameof(GameEntity.AddForceAtPosition), typeof(Vector3), typeof(Vector3), typeof(string));
        private static bool Prefix(GameEntity __instance, Vector3 __0, Vector3 __1) => EntityForce.PushAt(__instance, __0, __1);
    }

    [HarmonyPatch]
    internal static class EntityEffectPatch
    {
        private static IEnumerable<MethodBase> TargetMethods() => EntityForce.Overrides(nameof(GameEntity.AddEffect), typeof(string), typeof(float));
        private static bool Prefix(GameEntity __instance, string __0, float __1) => EntityForce.Affect(__instance, __0, __1);
    }

    [HarmonyPatch]
    internal static class LocalAttackPatch
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(HandItem_Melee), "ApplyHit");
            yield return AccessTools.Method(typeof(HandItem_Piton), nameof(HandItem_Piton.PitonHit));
            yield return AccessTools.Method(typeof(ItemExecutionModule_FollowerDefender), nameof(ItemExecutionModule_FollowerDefender.Execute));
        }

        [HarmonyPriority(Priority.First)]
        private static void Prefix(out bool __state) => __state = EntityForce.BeginAttack(Net.Active);
        private static void Finalizer(bool __state) => EntityForce.EndAttack(__state);
    }

    [HarmonyPatch(typeof(HandItem_Shoot), "CreateAttack")]
    internal static class ShotOwnerPatch
    {
        private static void Prefix(HandItem_Shoot __instance)
        {
            if (Net.Active && __instance.attackDamageInfo != null) __instance.attackDamageInfo.sourceEntity = ENT_Player.GetPlayer();
        }
    }

    [HarmonyPatch(typeof(Projectile), "HitInteractions")]
    internal static class LocalProjectileHitPatch
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(Projectile __instance, out bool __state) =>
            __state = EntityForce.BeginAttack(Net.Active && __instance.GetComponent<ProjectileOrigin>() != null);
        private static void Finalizer(bool __state) => EntityForce.EndAttack(__state);
    }
}
