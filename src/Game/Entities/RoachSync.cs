using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ClimbTogether.Game.Entities
{
    /// <summary>
    /// Explosive roaches ("beetles", <c>Denizen_Roach_Explosive</c>: Pipeworks waste, roach spawners).
    /// <para>Vanilla: <c>DEN_Roach.Kill</c> starts <c>DeathTimer</c>, which waits <c>(deathTime [+0.5 for "explosion"]) *
    /// Random.value</c>, instantiates <c>deathEffect</c> (<c>Roach_Explosion</c>: a <c>UT_Explosion</c>, 10 m mask, effect
    /// "Player" 3 m / 1 damage / force 1 → <c>ENT_Player.AddForce</c>) and destroys the roach. The explosion is ambient
    /// (<see cref="Explosions"/>): each machine pushes only its own player, so every client must see the blast.</para>
    /// <para>Bugs in a session:</para>
    /// <list type="bullet">
    /// <item>Killed on the host: the client's puppet replays the kill with its own random delay, but the host's copy is
    /// destroyed after the host's random delay and the despawn reaches the client first about half the time. The
    /// puppet (and its pending DeathTimer) is destroyed before it spawns the explosion: no blast, no push on the
    /// client.</item>
    /// <item>Killed by a client: the roach's "Explode Sphere" <c>CL_Button</c> (click, hammer, projectile) calls
    /// <c>Kill("player")</c> on the client's puppet, which is blocked (host-authoritative kills), and the button has no
    /// net id (child of a dynamic entity), so the press never reached the host. Nothing exploded anywhere.</item>
    /// </list>
    /// <para>Fix: the authority's death effect is announced (<see cref="RoachDeathFxMsg"/>) and every other peer spawns
    /// the same effect at that spot at once (puppets no longer spawn their own, so it happens exactly once per peer); a
    /// puppet roach killed by the local player is forwarded to the authority (<see cref="RoachKillRequestMsg"/>).</para>
    /// </summary>
    public static class RoachSync
    {
        public static int FxSent, FxApplied, FxPuppetSkipped, FxMissing, KillsForwarded, KillsApplied, KillsRejected;

        private static readonly Dictionary<string, GameObject> _fxByName = new Dictionary<string, GameObject>();
        private static readonly Dictionary<NetId, float> _forwarded = new Dictionary<NetId, float>();

        public static void Init()
        {
            Net.On<RoachKillRequestMsg>(OnKillRequest);
            Net.On<RoachDeathFxMsg>(OnDeathFx);
        }

        internal static void Clear() { _forwarded.Clear(); }

        private static bool IsExplosive(Object prefab)
        {
            var go = prefab as GameObject ?? (prefab as Component)?.gameObject;
            return go != null && go.GetComponentInChildren<UT_Explosion>(true) != null;
        }

        [ThreadStatic] private static DEN_Roach _dying;

        /// <summary>Inserted before <c>ldfld deathEffect</c> in the death coroutine: remembers whose effect is spawned.</summary>
        public static DEN_Roach NoteRoach(DEN_Roach roach) { _dying = roach; return roach; }

        /// <summary>Replaces <c>Object.Instantiate(deathEffect, pos, rot)</c> in <c>DEN_Roach.DeathTimer</c>.</summary>
        public static Object SpawnDeathEffect(Object prefab, Vector3 pos, Quaternion rot)
        {
            var roach = _dying;
            _dying = null;
            if (!Net.Active || prefab == null || roach == null || !IsExplosive(prefab)) return Object.Instantiate(prefab, pos, rot);
            var net = EntityNet.Of(roach);
            if (net == null || !net.IsRegistered) return Object.Instantiate(prefab, pos, rot);   // local-only roach
            if (!net.HasAuthority)
            {
                // the authority announces its blast; spawning ours too would push this player twice
                FxPuppetSkipped++;
                return null;
            }
            var go = Object.Instantiate(prefab, pos, rot);
            try
            {
                ushort level = LevelSpace.ToLocal(pos, out var local);
                Net.Send(new RoachDeathFxMsg { Id = net.Id, Level = level, LocalPos = local, Prefab = prefab.name }, Target.Others, Delivery.Reliable);
                FxSent++;
                CtLog.Info($"[Entities] roach {net.name} {net.Id} exploded at {pos.ToString("F2")} (level {level}): announced");
            }
            catch (Exception e) { CtLog.Warn("[Entities] roach death fx: " + e.Message); }
            return go;
        }

        private static void OnDeathFx(RoachDeathFxMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal) return;
            EntityNet net = Replicator.TryGet(m.Id, out var o) ? o as EntityNet : null;
            if (net != null && ctx.Sender != net.Authority && !ctx.FromHost) return;
            if (!LevelSpace.TryToWorld(m.Level, m.LocalPos, out var pos)) { FxMissing++; return; }   // level not loaded here
            GameObject prefab = (net?.Entity as DEN_Roach)?.deathEffect;
            if (prefab == null || prefab.name != m.Prefab) prefab = FindFx(m.Prefab);
            if (prefab == null) { FxMissing++; CtLog.Warn("[Entities] roach death fx: unknown prefab " + m.Prefab); return; }
            var go = Object.Instantiate(prefab, pos, Quaternion.identity);
            Explosions.MarkSpawned(go, Explosions.Mode.Ambient);   // this machine's player (and what it simulates)
            FxApplied++;
            var lp = ENT_Player.GetPlayer();
            CtLog.Info($"[Entities] roach {m.Id} exploded on #{ctx.Sender}: {m.Prefab} spawned here at {pos.ToString("F2")}" +
                       (lp != null ? $" ({Vector3.Distance(lp.transform.position, pos):0.0} m from the local player)" : ""));
        }

        private static GameObject FindFx(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            if (_fxByName.TryGetValue(name, out var fx) && fx != null) return fx;
            foreach (var r in Resources.FindObjectsOfTypeAll<DEN_Roach>())
                if (r != null && r.deathEffect != null && !_fxByName.ContainsKey(r.deathEffect.name)) _fxByName[r.deathEffect.name] = r.deathEffect;
            return _fxByName.TryGetValue(name, out fx) ? fx : null;
        }

        /// <summary>DEN_Roach.Kill prefix (before the puppet block): forward a kill the local player caused.</summary>
        internal static void BeforeKill(DEN_Roach roach, string type, Damageable.DamageInfo info)
        {
            if (!Net.Active || Net.Suppressed || EntityKills.ApplyingRemote || roach == null || roach.dead) return;
            var net = EntityNet.Of(roach);
            if (net == null || !net.IsRegistered || net.HasAuthority) return;
            var lp = ENT_Player.GetPlayer();
            bool own = type == "player" || (info != null && lp != null && info.sourceEntity == (GameEntity)lp);
            if (!own) return;
            if (_forwarded.TryGetValue(net.Id, out var at) && Time.time - at < 2f) return;
            _forwarded[net.Id] = Time.time;
            Net.Send(new RoachKillRequestMsg { Id = net.Id, Type = type ?? "" }, Target.ToPeer(net.Authority), Delivery.Reliable);
            KillsForwarded++;
            CtLog.Info($"[Entities] roach {net.name} {net.Id} killed here ({type}): forwarded to #{net.Authority}");
        }

        private static void OnKillRequest(RoachKillRequestMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal) return;
            if (!Replicator.TryGet(m.Id, out var o) || !(o is EntityNet net) || !net.HasAuthority || !(net.Entity is DEN_Roach roach) || roach.dead)
            { KillsRejected++; return; }
            var sender = PlayerRegistry.Get(ctx.Sender);
            if (sender == null || Vector3.Distance(sender.Position, roach.transform.position) > EntityKills.MaxHitDistance)
            { KillsRejected++; CtLog.Debug($"[Entities] roach kill from #{ctx.Sender} rejected"); return; }
            KillsApplied++;
            CtLog.Info($"[Entities] roach {net.name} {net.Id} killed by #{ctx.Sender} ({m.Type})");
            try { roach.Kill(string.IsNullOrEmpty(m.Type) ? "player" : m.Type, null); }
            catch (Exception e) { CtLog.Warn("[Entities] roach kill: " + e.Message); }
        }

        public static string Describe() =>
            $"roach fx sent {FxSent} applied {FxApplied} puppetSkipped {FxPuppetSkipped} missing {FxMissing} | kills fwd {KillsForwarded} applied {KillsApplied} rejected {KillsRejected}";
    }

    /// <summary>DEN_Roach.DeathTimer (iterator): the death effect goes through <see cref="RoachSync.SpawnDeathEffect"/>.</summary>
    [HarmonyPatch]
    internal static class RoachDeathTimerPatch
    {
        private static MethodBase TargetMethod()
        {
            // the compiler-generated iterator whose MoveNext reads DEN_Roach.deathEffect (DeathTimer; name not relied on)
            foreach (var mn in Candidates(typeof(DEN_Roach)))
            {
                try { if (IlReadsFx(mn)) return mn; }
                catch (Exception e) { CtLog.Debug("[Entities] roach iterator scan: " + e.Message); }
            }
            CtLog.Warn("[Entities] DEN_Roach: no coroutine reads deathEffect; explosive roaches stay vanilla");
            return null;
        }

        private static readonly FieldInfo Fx = AccessTools.Field(typeof(DEN_Roach), nameof(DEN_Roach.deathEffect));
        private static bool ReadsFx(CodeInstruction ci) => ci.opcode == OpCodes.Ldfld && Equals(ci.operand, Fx);

        /// <summary>Raw IL scan: "ldfld deathEffect" (0x7B + field token; same module as DEN_Roach).</summary>
        private static bool IlReadsFx(MethodInfo m)
        {
            var il = m.GetMethodBody()?.GetILAsByteArray();
            if (il == null || Fx == null || m.Module != Fx.Module) return false;
            int token = Fx.MetadataToken;
            for (int i = 0; i + 4 < il.Length; i++)
                if (il[i] == 0x7B && BitConverter.ToInt32(il, i + 1) == token) return true;
            return false;
        }

        /// <summary>MoveNext of every iterator nested (at any depth) in the type.</summary>
        private static IEnumerable<MethodInfo> Candidates(Type t)
        {
            foreach (var n in t.GetNestedTypes(BindingFlags.NonPublic | BindingFlags.Public))
            {
                if (typeof(System.Collections.IEnumerator).IsAssignableFrom(n))
                {
                    var mn = AccessTools.Method(n, "MoveNext");
                    if (mn != null) yield return mn;
                }
                foreach (var deeper in Candidates(n)) yield return deeper;
            }
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var list = instructions.ToList();
            var note = AccessTools.Method(typeof(RoachSync), nameof(RoachSync.NoteRoach));
            var wrapper = AccessTools.Method(typeof(RoachSync), nameof(RoachSync.SpawnDeathEffect));
            int fx = list.FindIndex(ReadsFx);
            int call = -1;
            for (int i = fx + 1; fx >= 0 && i < list.Count; i++)
            {
                if (list[i].opcode != OpCodes.Call || !(list[i].operand is MethodInfo m) || m.DeclaringType != typeof(Object) || m.Name != "Instantiate") continue;
                var ps = m.GetParameters();
                if (ps.Length == 3 && ps[1].ParameterType == typeof(Vector3) && ps[2].ParameterType == typeof(Quaternion)) call = i;
                break;
            }
            if (fx < 0 || call < 0)
            {
                CtLog.Warn("[Entities] DEN_Roach death coroutine: deathEffect Instantiate not found; explosive roaches stay vanilla");
                return list;
            }
            var orig = (MethodInfo)list[call].operand;
            // the roach is on the stack right before "ldfld deathEffect": remember it (NoteRoach returns it unchanged)
            list[call].operand = wrapper;
            if (orig.ReturnType != typeof(Object)) list.Insert(call + 1, new CodeInstruction(OpCodes.Castclass, orig.ReturnType));
            list.Insert(fx, new CodeInstruction(OpCodes.Call, note));
            return list;
        }
    }

    /// <summary>A puppet roach killed by the local player (its button's UnityEvent): ask the authority to kill it.</summary>
    [HarmonyPatch(typeof(DEN_Roach), nameof(DEN_Roach.Kill), new[] { typeof(string), typeof(Damageable.DamageInfo) })]
    internal static class RoachKillForwardPatch
    {
        [HarmonyPriority(Priority.High)]
        private static void Prefix(DEN_Roach __instance, string __0, Damageable.DamageInfo __1)
        {
            try { RoachSync.BeforeKill(__instance, __0, __1); }
            catch (Exception e) { CtLog.Debug("[Entities] roach kill forward: " + e.Message); }
        }
    }
}
