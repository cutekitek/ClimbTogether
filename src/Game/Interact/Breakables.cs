using System;
using System.Collections.Generic;
using ClimbTogether.Game.Entities;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    public static class Breakables
    {
        public const float MaxHitDistance = 60f;

        internal static readonly AccessTools.FieldRef<UT_Damage, bool> Dead = AccessTools.FieldRefAccess<UT_Damage, bool>("dead");
        private static readonly Dictionary<int, NetId> _eligible = new Dictionary<int, NetId>();

        public static int HitsSent, HitsApplied, HitsRejected, Kills, KillsApplied;

        public static bool Disabled;

        public static void Init()
        {
            Net.On<BreakableHitMsg>(OnHit);
            if (CommandLine.Has("-ct-no-breakables")) Disabled = true;
        }

        public static void Reset() => _eligible.Clear();

        internal static bool TryGetId(UT_Damage d, out NetId id)
        {
            id = NetId.None;
            if (d == null) return false;
            int key = d.GetInstanceID();
            if (_eligible.TryGetValue(key, out id)) return id.IsStatic;
            if (!StaticIds.TryGet(d.transform, out id) || !id.IsStatic) return false;
            if (d.GetComponentInParent<GameEntity>() != null) id = NetId.None;
            _eligible[key] = id;
            return id.IsStatic;
        }


        internal static void BeforeDamage(UT_Damage d, Damageable.DamageInfo info)
        {
            if (!Net.IsClient || Disabled || Net.Suppressed || d == null || info == null) return;
            if (!d.canDamage || (d.preventDamageAfterDeath && Dead(d))) return;
            var lp = ENT_Player.GetPlayer();
            bool own = lp != null && info.sourceEntity != null && info.sourceEntity == (GameEntity)lp;
            if (!own && !Explosions.ForwardingOwned) return;
            if (!TryGetId(d, out var id)) return;
            var local = PlayerRegistry.Local;
            if (local != null && !local.Alive) return;
            Net.Send(new BreakableHitMsg { Hit = DamageWire.From(id, -1, info) }, Target.Host, Delivery.Reliable);
            HitsSent++;
            CtLog.Debug($"[Breakables] hit on '{d.name}' ({id}) {info.amount:0.##} sent to the host");
        }


        private static void OnHit(BreakableHitMsg m, MessageContext ctx)
        {
            if (!Net.IsHost || ctx.IsLocal) return;
            var sender = PlayerRegistry.Get(ctx.Sender);
            var d = InteractScope.Resolve<UT_Damage>(m.Hit.Id);
            if (sender == null || !sender.Alive || d == null || !TryGetId(d, out _)) { HitsRejected++; return; }
            if (!(m.Hit.Amount >= 0f) || m.Hit.Amount > 500f) { HitsRejected++; return; }
            if (Vector3.Distance(sender.Position, d.transform.position) > MaxHitDistance)
            {
                HitsRejected++;
                CtLog.Debug($"[Breakables] rejected hit on '{d.name}' from #{ctx.Sender}: too far");
                return;
            }
            if (Dead(d) && d.preventDamageAfterDeath) return;
            var info = DamageWire.ToInfo(m.Hit, sender.Entity);
            if (info.position == Vector3.zero) info.position = d.transform.position;
            try
            {
                bool killed = d.Damage(info);
                HitsApplied++;
                CtLog.Info($"[Breakables] hit from #{ctx.Sender} on '{d.name}' ({m.Hit.Id}): {info.amount:0.##}, health {d.health:0.##}{(killed ? ", destroyed" : "")}");
            }
            catch (Exception e) { CtLog.Warn($"[Breakables] applying a hit on '{d.name}': {e.Message}"); }
        }

        internal static void AfterKill(UT_Damage d)
        {
            if (!Net.IsHost || Disabled || d == null || !TryGetId(d, out _)) return;
            Kills++;
            WorldStates.Record(d, WorldStateKind.Breakable, 1);
        }

        internal static bool Apply(UT_Damage d, int value)
        {
            if (d == null || value == 0 || Dead(d)) return false;
            d.Kill();
            KillsApplied++;
            CtLog.Info($"[Breakables] '{d.name}' destroyed by the host: kill chain replayed here");
            return true;
        }

        public static string Describe() => $"breakables hits sent={HitsSent} applied={HitsApplied} rejected={HitsRejected} kills={Kills} replayed={KillsApplied}";
    }

    [NetMessage(MsgIds.InteractBase + 4, RateLimit = 40)]
    public struct BreakableHitMsg : INetMessage
    {
        public DamageRequestMsg Hit;
        public void Write(BitWriter w) => Hit.Write(w);
        public void Read(BitReader r) { Hit = default; Hit.Read(r); }
    }

    [HarmonyPatch(typeof(UT_Damage), nameof(UT_Damage.Damage), new[] { typeof(Damageable.DamageInfo) })]
    internal static class Patch_UT_Damage_Damage_Breakables
    {
        private static void Prefix(UT_Damage __instance, Damageable.DamageInfo __0, out bool __state)
        {
            __state = false;
            if (!Net.Active) return;
            try { Breakables.BeforeDamage(__instance, __0); }
            catch (Exception e) { CtLog.Debug("[Breakables] damage prefix: " + e.Message); }
            __state = Net.IsClient && !Net.Suppressed;
            if (__state) InteractScope.EnterMirror();
        }

        private static Exception Finalizer(Exception __exception, bool __state)
        {
            if (__state) InteractScope.ExitMirror();
            return __exception;
        }
    }

    [HarmonyPatch(typeof(UT_Damage), nameof(UT_Damage.Kill))]
    internal static class Patch_UT_Damage_Kill_Breakables
    {
        private static void Postfix(UT_Damage __instance)
        {
            if (!Net.IsHost) return;
            try { Breakables.AfterKill(__instance); }
            catch (Exception e) { CtLog.Debug("[Breakables] kill postfix: " + e.Message); }
        }
    }
}
