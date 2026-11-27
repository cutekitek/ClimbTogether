using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    /// <summary>
    /// Puppet mode: on a machine that does not simulate an entity, its decision logic does not run.
    /// One prefix over the per-frame / collision / animation-event entry points declared on AIGameEntity, Denizen,
    /// DEN_BasicDenizen and every replicated DEN_* type. Base-class methods are reached only through the outermost
    /// override (skipped as a whole), so a single authority check per entry point covers the whole chain.
    /// Presentation (pose, animator, tongue/turret/tendril visuals) is driven by <see cref="EntityNet"/>.
    /// </summary>
    [HarmonyPatch]
    internal static class PuppetSkipPatch
    {
        internal static readonly HashSet<string> Names = new HashSet<string>
        {
            "Update", "FixedUpdate", "TickUpdate", "OnCollisionEnter", "OnCollisionStay", "OnTriggerEnter", "OnTriggerStay",
            "AttackAnimationEvent", "AttackCheck", "MassDrownCheck", "OnLeapHit", "BarkCheck", "TargetCheck",
        };

        private static IEnumerable<MethodBase> TargetMethods()
        {
            const BindingFlags F = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            int n = 0;
            foreach (var t in EntityFamilies.ReplicatedAiTypes())
            {
                foreach (var m in t.GetMethods(F))
                {
                    if (m.IsAbstract || m.IsGenericMethodDefinition || m.GetMethodBody() == null) continue;
                    // DEN_Barnacle and DEN_VentThing run their AI in LateUpdate
                    bool barnacleLate = m.Name == "LateUpdate" && (typeof(DEN_Barnacle).IsAssignableFrom(t) || typeof(DEN_VentThing).IsAssignableFrom(t));
                    if (!Names.Contains(m.Name) && !barnacleLate) continue;
                    n++;
                    yield return m;
                }
            }
            CtLog.Debug($"[Entities] puppet skip: {n} entry points");
        }

        private static bool Prefix(object __instance) => !(__instance is GameEntity ge) || !EntityNet.IsPuppet(ge);
    }

    /// <summary>Movement modules report the replicated walking/grounded flags on puppets (drives the animator).</summary>
    [HarmonyPatch]
    internal static class MovementAnimPatch
    {
        private static readonly AccessTools.FieldRef<DenizenMovementModule, GameEntity> Ent =
            AccessTools.FieldRefAccess<DenizenMovementModule, GameEntity>("ent");

        private static IEnumerable<MethodBase> TargetMethods()
        {
            foreach (var t in EntityFamilies.GameTypes())
            {
                if (!typeof(DenizenMovementModule).IsAssignableFrom(t)) continue;
                var w = EntityFamilies.Declared(t, nameof(DenizenMovementModule.IsWalking));
                if (w != null) yield return w;
                var g = EntityFamilies.Declared(t, nameof(DenizenMovementModule.IsGrounded));
                if (g != null) yield return g;
            }
        }

        private static void Postfix(DenizenMovementModule __instance, ref bool __result, MethodBase __originalMethod)
        {
            if (!Net.Active) return;
            var e = Ent(__instance);
            if (!EntityNet.IsPuppet(e)) return;
            var net = EntityNet.Of(e);
            __result = __originalMethod.Name == nameof(DenizenMovementModule.IsWalking) ? net.RepWalking : net.RepGrounded;
        }
    }

    /// <summary>
    /// DenizenAttackModule_Basic.AttackClass: authority broadcasts attack starts; puppets never run attack logic
    /// (an animation event or a stale coroutine must not hit the local player from a puppet).
    /// </summary>
    [HarmonyPatch]
    internal static class AttackPatches
    {
        internal static readonly Type AttackClassT = typeof(DenizenAttackModule_Basic.AttackClass);
        private static readonly FieldInfo AttackModuleF = AccessTools.Field(AttackClassT, "attackModule");
        internal static readonly FieldInfo AnimTriggerF = AccessTools.Field(AttackClassT, "attackAnimationTrigger");
        internal static readonly FieldInfo AttackSoundF = AccessTools.Field(AttackClassT, "attackSound");

        private static IEnumerable<MethodBase> TargetMethods()
        {
            foreach (var name in new[] { "Attack", "AttackActivate", "MeleeHitCheck", "ShootProjectile", "ChargeAttack" })
            {
                var m = AccessTools.Method(AttackClassT, name);
                if (m != null && !m.IsAbstract) yield return m;
            }
        }

        private static GameEntity Owner(object attack) => AIPlayer.SelfComponent(attack) as GameEntity;

        private static bool Prefix(object __instance) => !EntityNet.IsPuppet(Owner(__instance));

        private static void Postfix(object __instance, MethodBase __originalMethod)
        {
            if (!Net.Active || __originalMethod.Name != "Attack") return;
            var owner = Owner(__instance);
            var net = EntityNet.Of(owner);
            if (net == null || !net.HasAuthority || !net.IsRegistered) return;
            var module = AttackModuleF?.GetValue(__instance) as DenizenAttackModule_Basic;
            int idx = module?.attacks != null ? module.attacks.IndexOf((DenizenAttackModule_Basic.AttackClass)__instance) : -1;
            if (idx < 0 || idx > 254) return;
            Net.Send(new EntityAttackMsg { Id = net.Id, Attack = (byte)idx }, Target.Others, Delivery.Reliable);
        }

        /// <summary>Puppet side of <see cref="EntityAttackMsg"/>: animator trigger + attack sound.</summary>
        internal static void Play(EntityNet net, int idx)
        {
            var basic = net.Entity as DEN_BasicDenizen;
            var module = basic != null ? basic.attackModule as DenizenAttackModule_Basic : null;
            if (module?.attacks == null || idx < 0 || idx >= module.attacks.Count) return;
            var a = module.attacks[idx];
            string trig = AnimTriggerF?.GetValue(a) as string;
            var anim = module.animator != null ? module.animator : basic.animator;
            if (anim != null && !string.IsNullOrEmpty(trig)) anim.SetTrigger(trig);
            string snd = AttackSoundF?.GetValue(a) as string;
            if (!string.IsNullOrEmpty(snd) && basic.clipHandler != null) basic.clipHandler.PlaySound(snd);
        }
    }

    /// <summary>DEN_Turret.Shoot: never on puppets (damage is the authority's), shot broadcast as an event.</summary>
    [HarmonyPatch(typeof(DEN_Turret), nameof(DEN_Turret.Shoot))]
    internal static class TurretShootPatch
    {
        private static bool Prefix(DEN_Turret __instance) => !EntityNet.IsPuppet(__instance);

        private static void Postfix(DEN_Turret __instance)
        {
            if (!Net.Active) return;
            var net = EntityNet.Of(__instance);
            if (net == null || !net.HasAuthority || !net.IsRegistered) return;
            Net.Send(new TurretShotMsg { Id = net.Id }, Target.Others, Delivery.Unreliable);
        }
    }

    /// <summary>
    /// Ticks: a host tick that leaps onto a remote player's proxy hands authority to that player, who attaches it
    /// locally (camera-relative, drain damage on the real ENT_Player). Detaching gives authority back.
    /// </summary>
    [HarmonyPatch]
    internal static class TickPatches
    {
        [HarmonyPatch(typeof(DEN_Hopper_Tick), nameof(DEN_Hopper_Tick.OnLeapHit))]
        [HarmonyPostfix]
        private static void LeapHitPostfix(DEN_Hopper_Tick __instance, GameEntity __1)
        {
            if (!Net.IsHost || __instance == null || __instance.dead) return;
            var net = EntityNet.Of(__instance);
            if (net == null || !net.HasAuthority || !net.IsRegistered || TickNet.IsAttached(__instance)) return;
            var p = AIPlayer.ForEntity(__1);
            if (p == null || p.IsLocal || !p.Alive) return;
            Replicator.SetAuthority(net.Id, p.Peer);
            Net.Send(new TickAttachMsg { Id = net.Id }, Target.ToPeer(p.Peer), Delivery.Reliable);
        }

        [HarmonyPatch(typeof(DEN_Hopper_Tick), nameof(DEN_Hopper_Tick.Detach))]
        [HarmonyPostfix]
        private static void DetachPostfix(DEN_Hopper_Tick __instance)
        {
            if (!Net.IsClient) return;
            var net = EntityNet.Of(__instance);
            if (net != null && net.IsRegistered && net.HasAuthority) Replicator.ReleaseAuthority(net.Id);
        }
    }
}
