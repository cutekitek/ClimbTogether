using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using ClimbTogether.Game.Players;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Events;

namespace ClimbTogether.Game.Entities
{
    public sealed class GantryNet : TurretNet
    {
        private static readonly AccessTools.FieldRef<DEN_GantryTurret, bool> ShockStarted = AccessTools.FieldRefAccess<DEN_GantryTurret, bool>("hasShockStarted");
        private static readonly AccessTools.FieldRef<DEN_GantryTurret, bool> ShockWarned = AccessTools.FieldRefAccess<DEN_GantryTurret, bool>("hasPlayedShockWarning");
        private static readonly AccessTools.FieldRef<DEN_GantryTurret, bool> KnockedOut = AccessTools.FieldRefAccess<DEN_GantryTurret, bool>("isKnockedOut");

        private DEN_GantryTurret _gantry;
        private bool _seen, _started, _warned, _knocked;
        private byte _shocks;

        internal void NoteShock() => _shocks++;

        protected override void OnBind() { base.OnBind(); _gantry = Entity as DEN_GantryTurret; }

        protected override void WriteExtra(BitWriter w)
        {
            base.WriteExtra(w);
            w.WriteBool(_gantry != null && ShockStarted(_gantry));
            w.WriteBool(_gantry != null && ShockWarned(_gantry));
            w.WriteBool(_gantry != null && KnockedOut(_gantry));
            w.WriteByte(_shocks);
        }

        protected override void ReadExtra(BitReader r, double time)
        {
            base.ReadExtra(r, time);
            bool started = r.ReadBool(), warned = r.ReadBool(), knocked = r.ReadBool();
            byte shocks = r.ReadByte();
            if (r.Overflow || _gantry == null || HasAuthority) return;
            bool first = !_seen, shocked = !first && shocks != _shocks;
            bool start = started && !_started, stop = !started && _started, warn = warned && !_warned && !first;
            bool down = knocked && !_knocked, up = !knocked && _knocked;
            _seen = true; _started = started; _warned = warned; _knocked = knocked; _shocks = shocks;
            try
            {
                using (Net.Suppress())
                {
                    if (start) _gantry.shockStartEvent?.Invoke();
                    if (warn) _gantry.shockWarningEvent?.Invoke();
                    if (shocked) _gantry.shockFinishEvent?.Invoke();
                    if (shocked || stop) _gantry.shockStopEvent?.Invoke();
                    if (down) _gantry.knockoutStartEvent?.Invoke();
                    if (up) _gantry.knockoutEndEvent?.Invoke();
                }
            }
            catch (Exception e) { CtLog.Debug($"[Entities] gantry state {name}: {e.Message}"); }
        }

        protected override void PuppetUpdate()
        {
            base.PuppetUpdate();
            if (_gantry == null || _gantry.eyes == null || AI == null || AI.target == null || _gantry.dead) return;
            foreach (var eye in _gantry.eyes)
                if (eye != null && !DG.Tweening.DOTween.IsTweening(eye))
                    DG.Tweening.ShortcutExtensions.DOLocalRotate(eye, new Vector3(0f, 0f, UnityEngine.Random.Range(-90, 90)), UnityEngine.Random.Range(0.5f, 1.5f));
        }
    }

    [HarmonyPatch]
    internal static class GantryEventSounds
    {
        private static readonly MethodInfo Invoke = AccessTools.Method(typeof(UnityEvent), nameof(UnityEvent.Invoke));

        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(DEN_GantryTurret), nameof(DEN_GantryTurret.Update));
            yield return AccessTools.Method(typeof(DEN_GantryTurret), nameof(DEN_GantryTurret.Knockout));
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
        {
            int n = 0, expected = __originalMethod.Name == nameof(DEN_GantryTurret.Update) ? 4 : 1;
            foreach (var i in instructions)
            {
                if (i.Calls(Invoke))
                {
                    n++;
                    i.opcode = OpCodes.Call;
                    i.operand = AccessTools.Method(typeof(EntitySounds), nameof(EntitySounds.InvokeReplayed));
                }
                yield return i;
            }
            if (n != expected) CtLog.Warn($"[Entities] DEN_GantryTurret.{__originalMethod.Name}: found {n} events instead of {expected}, clients may hear some turret sounds twice");
        }
    }

    [HarmonyPatch(typeof(DEN_GantryTurret), nameof(DEN_GantryTurret.ShockPlayer))]
    internal static class GantryShockPatch
    {
        public static int RemoteShocks;

        private static readonly AccessTools.FieldRef<DEN_GantryTurret, float> ShockTime = AccessTools.FieldRefAccess<DEN_GantryTurret, float>("shockTime");
        private static readonly AccessTools.FieldRef<DEN_GantryTurret, bool> Charging = AccessTools.FieldRefAccess<DEN_GantryTurret, bool>("chargingPlayerShock");

        private static bool Prefix(DEN_GantryTurret __instance, out bool __state)
        {
            __state = __instance.canShockPlayer;
            if (!Net.Active) return true;
            var player = ENT_Player.GetPlayer();
            var origin = __instance.transform.position;
            if (__instance.canShockPlayer && player != null && Vector3.Distance(player.transform.position, origin) < __instance.shockRadius)
            {
                var info = __instance.shockDamageInfo.CopyDamageInfo();
                info.sourceEntity = __instance;
                info.sourceObject = __instance.gameObject;
                info.position = origin;
                player.Damage(info);
                player.DropHang(1.5f);
                player.GetSoftParent()?.Unparent();
                player.SetDirectionalForce(Vector3.Scale(player.transform.position - origin, new Vector3(1f, 0f, 0f)).normalized * __instance.shockForce + Vector3.up * 1.5f);
            }
            ShockTime(__instance) = 0f;
            EntitySounds.InvokeReplayed(__instance.shockFinishEvent);
            EntitySounds.InvokeReplayed(__instance.shockStopEvent);
            Charging(__instance) = false;
            (EntityNet.Of(__instance) as GantryNet)?.NoteShock();
            return false;
        }

        private static void Postfix(DEN_GantryTurret __instance, bool __state)
        {
            if (!Net.IsHost || !__state) return;
            var origin = __instance.transform.position;
            foreach (var p in PlayerRegistry.InRun)
            {
                if (p.IsLocal || !p.Alive) continue;
                if (!(p.Entity is RemotePlayerProxy proxy) || proxy == null) continue;
                if (Vector3.Distance(p.Position, origin) >= __instance.shockRadius) continue;
                var info = __instance.shockDamageInfo.CopyDamageInfo();
                info.sourceEntity = __instance;
                info.sourceObject = __instance.gameObject;
                info.position = origin;
                proxy.Damage(info);
                GripForward.Send(proxy, GripForward.Drop(0.8f));
                proxy.AddForce((p.Position - origin).normalized * __instance.shockForce + Vector3.up * 1.5f);
                RemoteShocks++;
                CtLog.Debug($"[Entities] gantry turret shocked remote player {p.Name}");
            }
        }
    }
}
