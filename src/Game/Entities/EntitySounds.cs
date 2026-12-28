using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Events;

namespace ClimbTogether.Game.Entities
{
    [NetMessage(MsgIds.EntitiesBase + 53, RateLimit = 120)]
    public struct EntitySoundMsg : INetMessage
    {
        public NetId Id;
        public string Sound;
        public float Volume;
        public bool Placed;
        public ushort Level;
        public Vector3 LocalPos;

        public void Write(BitWriter w)
        {
            w.WriteNetId(Id); w.WriteString(Sound, 64); w.WriteHalf(Volume); w.WriteBool(Placed);
            if (Placed) { w.WriteVarUInt(Level); w.WritePos(LocalPos); }
        }

        public void Read(BitReader r)
        {
            Id = r.ReadNetId(); Sound = r.ReadString(64); Volume = r.ReadHalf(); Placed = r.ReadBool();
            if (Placed) { Level = (ushort)r.ReadVarUInt(); LocalPos = r.ReadPos(); }
        }
    }

    public static class EntitySounds
    {
        private const float RepeatGap = 0.1f, MaxVolume = 4f;
        internal static GameEntity Simulated;

        private static readonly HashSet<string> SentAsState = new HashSet<string>
        {
            "turret:shoot", "turret:activate", "turret:deactivate", "turret:pushover", "denizen:chase-spinup", "hand:grabplayer", "hand:dropplayer",
        };

        private static readonly Dictionary<(int, string), float> _next = new Dictionary<(int, string), float>();
        public static int Sent, Played, Unknown;

        internal static void Clear() { _next.Clear(); Simulated = null; }

        internal static void InvokeReplayed(UnityEvent e)
        {
            var outer = Simulated;
            Simulated = null;
            try { e?.Invoke(); }
            finally { Simulated = outer; }
        }

        private static UT_AudioClipHandler HandlerOf(GameEntity e)
        {
            var ai = e as AIGameEntity;
            return ai != null && ai.clipHandler != null ? ai.clipHandler : e.GetComponent<UT_AudioClipHandler>();
        }

        private static bool ReplayedFromState(GameEntity e, string sound) =>
            (e is DEN_Turret || e is DEN_RatKing || e is DEN_VentThing) && SentAsState.Contains(sound);

        internal static bool AnyoneNear(EntityNet net)
        {
            if (net.AlwaysRelevant) return true;
            foreach (var p in PlayerRegistry.InRun)
                if (!p.IsLocal && Vector3.Distance(p.Position, net.transform.position) <= net.RelevanceRadius) return true;
            return false;
        }

        internal static void Relay(UT_AudioClipHandler handler, string sound, float volume, Vector3? at)
        {
            var e = Simulated;
            if (e == null || !Net.Active || string.IsNullOrEmpty(sound) || HandlerOf(e) != handler) return;
            var net = EntityNet.Of(e);
            if (net == null || !net.HasAuthority || !net.IsWired || ReplayedFromState(e, sound) || !handler.HasSound(sound)) return;
            var key = (e.GetInstanceID(), sound);
            if (_next.TryGetValue(key, out float next) && Time.unscaledTime < next) return;
            _next[key] = Time.unscaledTime + RepeatGap;
            if (!AnyoneNear(net)) return;
            var m = new EntitySoundMsg { Id = net.WireId, Sound = sound, Volume = volume, Placed = at.HasValue };
            if (at.HasValue) m.Level = LevelSpace.ToLocal(at.Value, out m.LocalPos);
            Net.Send(m, Target.Others, Delivery.Reliable);
            Sent++;
        }

        internal static void OnMessage(EntitySoundMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal) return;
            var net = EntityNet.Resolve(m.Id);
            if (net == null || net.HasAuthority || net.Entity == null || ctx.Sender != net.WireAuthority || !net.Entity.gameObject.activeInHierarchy) return;
            if (!Players.Finite.Ok(m.Volume)) return;
            float volume = Mathf.Clamp(m.Volume, 0f, MaxVolume);
            try
            {
                var handler = HandlerOf(net.Entity);
                if (handler == null) return;
                handler.Initialize();
                if (!handler.HasSound(m.Sound)) { Unknown++; return; }
                if (m.Placed && Players.Finite.Ok(m.LocalPos) && LevelSpace.TryToWorld(m.Level, m.LocalPos, out var at)) handler.PlaySound(m.Sound, at);
                else handler.PlaySound(m.Sound, volume);
                Played++;
                net.OnRelayedSound(m.Sound, volume);
            }
            catch (Exception e) { CtLog.Debug($"[Entities] sound {m.Sound} on {net.name}: {e.Message}"); }
        }

        public static string Describe() => $"enemy sounds sent {Sent} played {Played} unknown {Unknown}";
    }

    [HarmonyPatch(typeof(UT_AudioClipHandler))]
    internal static class EntitySoundPatches
    {
        [HarmonyPatch(nameof(UT_AudioClipHandler.PlaySound), new[] { typeof(string) })]
        [HarmonyPostfix]
        private static void Plain(UT_AudioClipHandler __instance, string __0)
        {
            if (EntitySounds.Simulated != null) EntitySounds.Relay(__instance, __0, 1f, null);
        }

        [HarmonyPatch(nameof(UT_AudioClipHandler.PlaySound), new[] { typeof(string), typeof(float) })]
        [HarmonyPostfix]
        private static void Scaled(UT_AudioClipHandler __instance, string __0, float __1)
        {
            if (EntitySounds.Simulated != null) EntitySounds.Relay(__instance, __0, __1, null);
        }

        [HarmonyPatch(nameof(UT_AudioClipHandler.PlaySound), new[] { typeof(string), typeof(Vector3) })]
        [HarmonyPostfix]
        private static void Placed(UT_AudioClipHandler __instance, string __0, Vector3 __1)
        {
            if (EntitySounds.Simulated != null) EntitySounds.Relay(__instance, __0, 1f, __1);
        }
    }

    [HarmonyPatch]
    internal static class AuthorityOnlySoundScope
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            foreach (var m in PuppetSkipPatch.Targets()) yield return m;
            foreach (var t in EntityFamilies.ReplicatedAiTypes())
            {
                var m = EntityFamilies.Declared(t, nameof(GameEntity.Damage), typeof(Damageable.DamageInfo));
                if (m != null) yield return m;
            }
            yield return AccessTools.Method(typeof(DEN_GantryTurret), nameof(DEN_GantryTurret.Knockout));
        }

        [HarmonyPriority(Priority.First)]
        private static void Prefix(GameEntity __instance, out GameEntity __state) { __state = EntitySounds.Simulated; EntitySounds.Simulated = __instance; }
        private static void Finalizer(GameEntity __state) => EntitySounds.Simulated = __state;
    }

    [HarmonyPatch]
    internal static class ReplayedSoundScope
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            var kill = new[] { typeof(string), typeof(Damageable.DamageInfo) };
            yield return AccessTools.Method(typeof(GameEntity), nameof(GameEntity.Kill), kill);
            foreach (var t in EntityFamilies.ReplicatedAiTypes())
            {
                var k = EntityFamilies.Declared(t, nameof(GameEntity.Kill), kill);
                if (k != null) yield return k;
                var s = EntityFamilies.Declared(t, nameof(AIGameEntity.ChangeState), typeof(string));
                if (s != null) yield return s;
            }
        }

        [HarmonyPriority(Priority.First)]
        private static void Prefix(out GameEntity __state) { __state = EntitySounds.Simulated; EntitySounds.Simulated = null; }
        private static void Finalizer(GameEntity __state) => EntitySounds.Simulated = __state;
    }

    [HarmonyPatch]
    internal static class AttackRoutineSoundScope
    {
        private static readonly Dictionary<Type, FieldInfo> _outer = new Dictionary<Type, FieldInfo>();

        private static IEnumerable<MethodBase> TargetMethods() => Routines(typeof(DenizenAttackModule_Basic));

        private static IEnumerable<MethodBase> Routines(Type type)
        {
            foreach (var t in type.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (typeof(IEnumerator).IsAssignableFrom(t) && !t.IsGenericTypeDefinition) yield return AccessTools.Method(t, "MoveNext");
                foreach (var m in Routines(t)) yield return m;
            }
        }

        private static GameEntity Owner(object routine)
        {
            for (int depth = 0; routine != null && depth < 4; depth++)
            {
                if (routine is DenizenAttackModule_Basic || routine is DenizenAttackModule_Basic.AttackClass) return AIPlayer.SelfComponent(routine) as GameEntity;
                var t = routine.GetType();
                if (!_outer.TryGetValue(t, out var f)) _outer[t] = f = AccessTools.Field(t, "<>4__this");
                routine = f?.GetValue(routine);
            }
            return null;
        }

        [HarmonyPriority(Priority.First)]
        private static void Prefix(object __instance, out GameEntity __state)
        {
            __state = EntitySounds.Simulated;
            if (Net.Active) EntitySounds.Simulated = Owner(__instance);
        }
        private static void Finalizer(GameEntity __state) => EntitySounds.Simulated = __state;
    }

    [HarmonyPatch]
    internal static class PuppetFootsteps
    {
        private static bool Moving(DEN_BasicDenizen e, float threshold, out bool puppet)
        {
            var net = Net.Active ? EntityNet.Of(e) : null;
            puppet = net != null && !net.HasAuthority;
            return puppet && !e.dead && net.PuppetSpeed > threshold;
        }

        [HarmonyPatch(typeof(DEN_BasicDenizen), nameof(DEN_BasicDenizen.PlayFootstepSound))]
        [HarmonyPrefix]
        private static bool Walker(DEN_BasicDenizen __instance)
        {
            if (Moving(__instance, __instance.footstepSoundVelocityThreshold, out bool puppet))
            {
                __instance.clipHandler?.PlaySound(__instance.footstepSound);
                __instance.eventOnStep?.Invoke();
            }
            return !puppet;
        }

        [HarmonyPatch(typeof(DEN_BasicNavigator), nameof(DEN_BasicNavigator.PlayFootstepSound))]
        [HarmonyPrefix]
        private static bool Navigator(DEN_BasicNavigator __instance)
        {
            if (!Net.Active || !EntityNet.IsPuppet(__instance)) return true;
            if (!__instance.dead && EntityNet.Of(__instance).PuppetSpeed > __instance.footstepSoundVelocityThreshold) __instance.clipHandler?.PlaySound(__instance.footstepSound);
            return false;
        }

        [HarmonyPatch(typeof(DEN_Barnacle_Zombie), nameof(DEN_Barnacle_Zombie.PlayFootstepSound))]
        [HarmonyPrefix]
        private static bool Zombie(DEN_Barnacle_Zombie __instance)
        {
            if (Moving(__instance, __instance.footstepSoundVelocityThreshold, out bool puppet)) __instance.clipHandler?.PlaySound(__instance.footstepSoundID);
            return !puppet;
        }
    }
}
