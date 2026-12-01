using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    /// <summary>
    /// Host-authoritative entity health.
    /// <list type="bullet">
    /// <item>Non-authority: <c>GameEntity.Damage</c> / <c>ENT_Hitbox.Damage</c> on a puppet never applies. If the hit came
    /// from the local player it becomes a <see cref="DamageRequestMsg"/> to the entity's authority (hitbox index kept so
    /// armor / independent hitbox health apply on the authority). Fire ticks, traps, drowning etc. are ignored on puppets
    /// (the authority's own copy experiences them).</item>
    /// <item>Authority: validates the request (entity exists and alive, attacker's player within reach) and applies it
    /// through the real Damage path; deaths are broadcast by the Kill postfix.</item>
    /// <item><c>Kill</c> on a puppet only runs when replaying the authority's <see cref="EntityKilledMsg"/>.</item>
    /// </list>
    /// Player damage caused by entities is NOT handled here: the host's AI hits the remote player's proxy and WS-D
    /// forwards it to the victim, who applies it once (we never touch ENT_Player.Damage).
    /// </summary>
    public static class EntityKills
    {
        /// <summary>Max distance between the attacker's player and the entity for a DamageRequest to be accepted.</summary>
        public const float MaxHitDistance = 90f;

        /// <summary>Static entities killed this run (NetId values), replayed to joiners.</summary>
        public static readonly HashSet<uint> StaticKillLedger = new HashSet<uint>();

        /// <summary>Ledger entries received at join for levels not indexed yet.</summary>
        internal static readonly HashSet<uint> PendingLedger = new HashSet<uint>();

        [ThreadStatic] internal static bool ApplyingRemote;

        public static int RequestsSent, RequestsApplied, RequestsRejected, KillsSent, KillsApplied;

        internal static readonly Dictionary<EntityNet, float> _hurtThrottle = new Dictionary<EntityNet, float>();

        /// <summary>Entities whose GameEntity.Start ran (via CL_GameManager.gameEntityOnStart, EntitiesModule).</summary>
        private static readonly HashSet<int> _started = new HashSet<int>();
        private sealed class Deferred { public string Type; public byte Killer; public float Since; public int ActiveTicks; }
        private static readonly Dictionary<EntityNet, Deferred> _deferred = new Dictionary<EntityNet, Deferred>();
        public static int KillsDeferred;

        internal static void MarkStarted(GameEntity e) { if (e != null) _started.Add(e.GetInstanceID()); }

        /// <summary>A remote kill for an entity whose Start has not run yet (level just built, a joiner's ledger replay) waits:
        /// vanilla Kill overrides use fields set in Start (DEN_Barnacle: clipHandler, tongueInterface) and threw halfway
        /// through, after dead was already set (no tongue kill, no death animation).</summary>
        public static void ApplyRemoteKill(EntityNet net, string type, byte killer)
        {
            if (net == null || net.Entity == null || net.Entity.dead) return;
            // a denizen item the local player carries (hand / bag) is theirs: a remote / replayed kill never reaches it
            if (Interact.Items.FixesOn && Interact.Items.IsInLocalInventory(net.Entity.gameObject)) { Interact.Items.ResyncKept++; return; }
            if (!_started.Contains(net.Entity.GetInstanceID()))
            {
                if (!_deferred.ContainsKey(net))
                {
                    _deferred[net] = new Deferred { Type = type, Killer = killer, Since = Time.unscaledTime };
                    KillsDeferred++;
                }
                return;
            }
            KillNow(net, type, killer);
        }

        /// <summary>Runs deferred kills once the entity started, or has been active for two ticks (Start always runs before
        /// an enabled object's first Update), or after 30 s.</summary>
        internal static void TickDeferred()
        {
            if (_deferred.Count == 0) return;
            List<EntityNet> done = null;
            foreach (var kv in _deferred)
            {
                var net = kv.Key; var d = kv.Value;
                bool gone = net == null || net.Entity == null || net.Entity.dead;
                bool ready = !gone && (_started.Contains(net.Entity.GetInstanceID())
                                       || (net.Entity.isActiveAndEnabled && ++d.ActiveTicks >= 2)
                                       || Time.unscaledTime - d.Since > 30f);
                if (gone || ready) (done ?? (done = new List<EntityNet>())).Add(net);
            }
            if (done == null) return;
            foreach (var net in done)
            {
                var d = _deferred[net];
                _deferred.Remove(net);
                if (net == null || net.Entity == null || net.Entity.dead) continue;
                CtLog.Info($"[Entities] deferred remote kill of {net.name} applied {Time.unscaledTime - d.Since:0.00} s late (started={_started.Contains(net.Entity.GetInstanceID())})");
                KillNow(net, d.Type, d.Killer);
            }
        }

        private static void KillNow(EntityNet net, string type, byte killer)
        {
            var info = Damageable.DamageInfo.CreateDamageInfo(0f, type ?? "");
            if (killer == Net.LocalPeer && killer != NetConst.InvalidPeer) info.sourceEntity = ENT_Player.GetPlayer();
            else if (killer != NetConst.InvalidPeer) info.sourceEntity = PlayerRegistry.Get(killer)?.Entity;
            bool prev = ApplyingRemote;
            ApplyingRemote = true;
            try { using (Net.Suppress()) net.Entity.Kill(type ?? "", info); KillsApplied++; }
            catch (Exception e) { CtLog.Warn($"[Entities] remote kill of {net.name} failed: {e.Message}"); }
            finally { ApplyingRemote = prev; }
        }

        internal static void OnKilledMsg(EntityKilledMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal) return;
            var net = EntityNet.Resolve(m.Id);
            if (net == null)
            {
                if (m.Id.IsStatic) PendingLedger.Add(m.Id.Value); // level not loaded here yet
                return;
            }
            if (ctx.Sender != net.WireAuthority && ctx.Sender != net.Authority && !ctx.FromHost) return;
            if (m.Id.IsStatic) StaticKillLedger.Add(m.Id.Value);
            if (net.HasAuthority) return;
            ApplyRemoteKill(net, m.Type, m.Killer);
        }

        internal static void OnDamageRequest(DamageRequestMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal) return;
            var net = EntityNet.Resolve(m.Id);
            if (net == null || !net.HasAuthority || net.Entity == null || net.Entity.dead)
            { RequestsRejected++; return; }
            var sender = PlayerRegistry.Get(ctx.Sender);
            if (sender == null) { RequestsRejected++; return; }
            if (Vector3.Distance(sender.Position, net.Entity.transform.position) > MaxHitDistance)
            {
                RequestsRejected++;
                CtLog.Debug($"[Entities] rejected hit on {net.name} from #{ctx.Sender}: too far");
                return;
            }
            if (!(m.Amount >= 0f) || m.Amount > 500f) { RequestsRejected++; return; }

            var info = DamageWire.ToInfo(m, sender.Entity);
            if (info.position == Vector3.zero) info.position = net.Entity.transform.position;
            try
            {
                if (m.Hitbox >= 0)
                {
                    var hbs = Hitboxes(net.Entity);
                    if (m.Hitbox < hbs.Length && hbs[m.Hitbox] != null) hbs[m.Hitbox].Damage(info);
                    else net.Entity.Damage(info);
                }
                else net.Entity.Damage(info);
                RequestsApplied++;
            }
            catch (Exception e) { CtLog.Warn($"[Entities] applying hit on {net.name}: {e.Message}"); }
        }

        internal static ENT_Hitbox[] Hitboxes(GameEntity e)
        {
            var list = e.GetComponentsInChildren<ENT_Hitbox>(true);
            return list;
        }

        internal static short HitboxIndex(GameEntity e, ENT_Hitbox hb)
        {
            var list = Hitboxes(e);
            int i = Array.IndexOf(list, hb);
            return (short)i;
        }

        /// <summary>Non-authority: forward the local player's hit. Returns true if it was forwarded.</summary>
        internal static bool Forward(EntityNet net, short hitbox, Damageable.DamageInfo info)
        {
            if (info == null || net == null || !net.IsWired) return false;
            var lp = ENT_Player.GetPlayer();
            bool own = lp != null && info.sourceEntity != null && info.sourceEntity == (GameEntity)lp;
            if (!own && !Explosions.ForwardingOwned) return false; // owned explosions forward sourceless hits too
            var msg = DamageWire.From(net.WireId, hitbox, info);
            Net.Send(msg, Target.ToPeer(net.WireAuthority), Delivery.Reliable);
            RequestsSent++;
            // optimistic cosmetic feedback
            try
            {
                var e = net.Entity;
                if (e != null && !string.IsNullOrEmpty(e.hitParticle))
                    FXManager.PlayParticle(e.hitParticle, info.position, Mathf.Clamp(Mathf.CeilToInt(25f * info.amount), 1, 60));
            }
            catch { }
            return true;
        }

        internal static void Clear()
        {
            StaticKillLedger.Clear(); PendingLedger.Clear(); _hurtThrottle.Clear(); _deferred.Clear(); _started.Clear();
        }
    }

    /// <summary>GameEntity.Damage + every replicated denizen override.</summary>
    [HarmonyPatch]
    internal static class EntityDamagePatch
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(GameEntity), nameof(GameEntity.Damage), new[] { typeof(Damageable.DamageInfo) });
            foreach (var t in EntityFamilies.ReplicatedAiTypes())
            {
                var m = EntityFamilies.Declared(t, nameof(GameEntity.Damage), typeof(Damageable.DamageInfo));
                if (m != null) yield return m;
            }
        }

        private static bool Prefix(GameEntity __instance, Damageable.DamageInfo __0, ref bool __result)
        {
            if (!Net.Active) return true;
            var net = EntityNet.Of(__instance);
            if (net == null || net.HasAuthority) return true;
            EntityKills.Forward(net, -1, __0);
            __result = false;
            return false;
        }

        private static void Postfix(GameEntity __instance, Damageable.DamageInfo __0)
        {
            if (!Net.Active || __0 == null || __0.amount <= 0f) return;
            var net = EntityNet.Of(__instance);
            if (net == null || !net.HasAuthority || !net.IsWired || __instance.dead) return;
            float now = Time.time;
            if (EntityKills._hurtThrottle.TryGetValue(net, out var next) && now < next) return;
            EntityKills._hurtThrottle[net] = now + 0.25f;
            Net.Send(new EntityHurtMsg { Id = net.WireId }, Target.Others, Delivery.Unreliable);
        }
    }

    /// <summary>ENT_Hitbox.Damage on a puppet: forward with the hitbox index (armor / sub-health stay authoritative).</summary>
    [HarmonyPatch(typeof(ENT_Hitbox), nameof(ENT_Hitbox.Damage), new[] { typeof(Damageable.DamageInfo) })]
    internal static class HitboxDamagePatch
    {
        private static bool Prefix(ENT_Hitbox __instance, Damageable.DamageInfo __0, ref bool __result)
        {
            if (!Net.Active) return true;
            var e = __instance.entity;
            var net = EntityNet.Of(e);
            if (net == null || net.HasAuthority) return true;
            EntityKills.Forward(net, EntityKills.HitboxIndex(e, __instance), __0);
            __result = false;
            return false;
        }
    }

    /// <summary>GameEntity.Kill + overrides: blocked on puppets (unless replaying), broadcast by the authority.</summary>
    [HarmonyPatch]
    internal static class EntityKillPatch
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            var sig = new[] { typeof(string), typeof(Damageable.DamageInfo) };
            yield return AccessTools.Method(typeof(GameEntity), nameof(GameEntity.Kill), sig);
            foreach (var t in EntityFamilies.ReplicatedAiTypes())
            {
                var m = EntityFamilies.Declared(t, nameof(GameEntity.Kill), sig);
                if (m != null) yield return m;
            }
        }

        private static bool Prefix(GameEntity __instance)
        {
            if (!Net.Active || EntityKills.ApplyingRemote || Net.Suppressed) return true;
            var net = EntityNet.Of(__instance);
            return net == null || net.HasAuthority;
        }

        private static void Postfix(GameEntity __instance, string __0, Damageable.DamageInfo __1)
        {
            if (!Net.Active || __instance == null || !__instance.dead) return;
            var net = EntityNet.Of(__instance);
            if (net == null || !net.HasAuthority || !net.IsWired || net.KillSent) return;
            net.KillSent = true;
            byte killer = __1 != null ? AIPlayer.PeerOf(__1.sourceEntity) : NetConst.InvalidPeer;
            var id = net.WireId;   // a denizen item (grub, roach...) is addressed by its world item id
            if (id.IsStatic) EntityKills.StaticKillLedger.Add(id.Value);
            Net.Send(new EntityKilledMsg { Id = id, Type = __0 ?? "", Killer = killer }, Target.Others, Delivery.Reliable);
            EntityKills.KillsSent++;
        }
    }

    /// <summary>
    /// Kill drops: the object GameEntity.Kill instantiates (destroyObject). On the authority, replicated content
    /// inside it (items, props) is announced through SpawnRouting; when a puppet replays a remote kill, that content
    /// is stripped from the local copy so loot exists once.
    /// </summary>
    [HarmonyPatch(typeof(GameEntity), nameof(GameEntity.Kill), new[] { typeof(string), typeof(Damageable.DamageInfo) })]
    internal static class KillDropsPatch
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var list = instructions.ToList();
            var wrapper = AccessTools.Method(typeof(KillDropsPatch), nameof(InstantiateDrop));
            int n = 0;
            for (int i = 0; i < list.Count; i++)
            {
                if ((list[i].opcode == OpCodes.Call) && list[i].operand is MethodInfo m && m.DeclaringType == typeof(UnityEngine.Object) &&
                    m.Name == "Instantiate" && m.IsGenericMethod && m.GetGenericArguments()[0] == typeof(GameObject) && m.GetParameters().Length == 4 &&
                    m.GetParameters()[3].ParameterType == typeof(Transform))
                {
                    list[i].operand = wrapper; n++;
                }
            }
            if (n != 1) CtLog.Warn($"[Entities] KillDrops: expected 1 Instantiate in GameEntity.Kill, found {n} (drops not replicated)");
            return list;
        }

        /// <summary>Entity whose base GameEntity.Kill is running (kill drops are attributed to it).</summary>
        [ThreadStatic] private static GameEntity _killing;

        private static void Prefix(GameEntity __instance, out GameEntity __state) { __state = _killing; _killing = __instance; }
        private static void Finalizer(GameEntity __state) { _killing = __state; }

        public static GameObject InstantiateDrop(GameObject prefab, Vector3 pos, Quaternion rot, Transform parent)
        {
            var go = UnityEngine.Object.Instantiate(prefab, pos, rot, parent);
            if (!Net.Active || go == null) return go;
            try
            {
                // explosions in the drop: the authority's copy applies damage, replayed copies are presentation
                if (EntityKills.ApplyingRemote) Explosions.MarkSpawned(go, Explosions.Mode.Echo);
                else
                {
                    var net = EntityNet.Of(_killing);
                    if (net != null && net.HasAuthority && net.IsRegistered) Explosions.MarkSpawned(go, Explosions.Mode.Owned);
                }

                if (EntityKills.ApplyingRemote)
                {
                    foreach (var it in go.GetComponentsInChildren<Item_Object>(true)) UnityEngine.Object.Destroy(it.gameObject);
                    foreach (var p in go.GetComponentsInChildren<CL_Prop>(true)) UnityEngine.Object.Destroy(p.gameObject);
                }
                else if (Net.IsHost)
                {
                    foreach (var it in go.GetComponentsInChildren<Item_Object>(true)) SpawnCapture.Queue(it.gameObject);
                    foreach (var p in go.GetComponentsInChildren<CL_Prop>(true)) SpawnCapture.Queue(p.gameObject);
                }
            }
            catch (Exception e) { CtLog.Debug("[Entities] kill drops: " + e.Message); }
            return go;
        }
    }
}
