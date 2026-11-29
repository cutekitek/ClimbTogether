using System;
using System.Collections.Generic;
using ClimbTogether.Game.Entities;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    /// <summary>
    /// Static breakables: level objects with a <c>UT_Damage</c> (health, DamageEvent / damage tiers, KillEvent) that no
    /// GameEntity owns. Examples are the Core electrical boxes (<c>Prop_ElectricalBox_Base</c> in
    /// M6_Core_Production_01..03, Stress_P1/P2), drop ladders, glass panes (KillEvent → UT_ShatterProp.Shatter) and
    /// hammer-breakable covers.
    /// <para>Vanilla: only the local player's own hammer swing reaches <c>HandItem_Melee.ApplyHit</c> →
    /// <c>Damageable.Damage</c>, so KillEvent fired only on the machine of the player who broke the object. The Core
    /// electrical box's KillEvent toggles <c>UT_Toggle.Activate</c> → <c>UT_ActivatableController.ActivateAllGroups</c> →
    /// climbing bollards (<c>UT_Door.Close</c>). Clients never close a synced door themselves (Doors), and the host never
    /// heard of the hit. So a client saw the box explode, but no bollard came out on either machine.</para>
    /// <list type="bullet">
    /// <item>Client: the local player's hit (own source, or an explosion the player owns) still runs vanilla here for
    /// instant feedback, and is forwarded to the host (<see cref="BreakableHitMsg"/>).</item>
    /// <item>Host: validates (static object, sender alive and within <see cref="MaxHitDistance"/>) and applies the hit to
    /// its copy, so the vanilla health / tiers / KillEvent run where the world state lives (doors, toggles...).</item>
    /// <item>Death: host-authoritative world state (<see cref="WorldStateKind.Breakable"/>: live batch, level request,
    /// join ledger). A client whose copy is still alive runs <c>UT_Damage.Kill</c> under the apply scope, so its whole
    /// KillEvent chain (materials, FX, toggles, door closes) replays there.</item>
    /// </list>
    /// </summary>
    public static class Breakables
    {
        public const float MaxHitDistance = 60f;

        internal static readonly AccessTools.FieldRef<UT_Damage, bool> Dead = AccessTools.FieldRefAccess<UT_Damage, bool>("dead");
        /// <summary>Instance id → static id, or NetId.None when the UT_Damage is not a synced static breakable.</summary>
        private static readonly Dictionary<int, NetId> _eligible = new Dictionary<int, NetId>();

        public static int HitsSent, HitsApplied, HitsRejected, Kills, KillsApplied;

        /// <summary><c>-ct-no-breakables</c>: vanilla behaviour, for before / after comparisons.</summary>
        public static bool Disabled;

        public static void Init()
        {
            Net.On<BreakableHitMsg>(OnHit);
            foreach (var a in Environment.GetCommandLineArgs())
                if (string.Equals(a, "-ct-no-breakables", StringComparison.OrdinalIgnoreCase)) Disabled = true;
        }

        public static void Reset() => _eligible.Clear();

        /// <summary>A static level UT_Damage that no GameEntity owns (entity parts are Entities' business).</summary>
        internal static bool TryGetId(UT_Damage d, out NetId id)
        {
            id = NetId.None;
            if (d == null) return false;
            int key = d.GetInstanceID();
            if (_eligible.TryGetValue(key, out id)) return id.IsStatic;
            if (!StaticIds.TryGet(d.transform, out id) || !id.IsStatic) return false;   // level not indexed yet: ask again later
            if (d.GetComponentInParent<GameEntity>() != null) id = NetId.None;
            _eligible[key] = id;
            return id.IsStatic;
        }

        // ------------------------------------------------------------------ client: forward own hits

        /// <summary>UT_Damage.Damage prefix (always runs vanilla afterwards).</summary>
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

        // ------------------------------------------------------------------ host: apply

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

        /// <summary>UT_Damage.Kill postfix (host): the object is dead for everyone.</summary>
        internal static void AfterKill(UT_Damage d)
        {
            if (!Net.IsHost || Disabled || d == null || !TryGetId(d, out _)) return;
            Kills++;
            WorldStates.Record(d, WorldStateKind.Breakable, 1);
        }

        /// <summary>Client: apply the host's "destroyed" (inside WorldStates' apply scope). True if something changed.</summary>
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

    /// <summary>Client → host: the local player hit static breakable <c>Hit.Id</c> (a UT_Damage; Hitbox unused).</summary>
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
        private static void Prefix(UT_Damage __instance, Damageable.DamageInfo __0)
        {
            if (!Net.Active) return;
            try { Breakables.BeforeDamage(__instance, __0); }
            catch (Exception e) { CtLog.Debug("[Breakables] damage prefix: " + e.Message); }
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
