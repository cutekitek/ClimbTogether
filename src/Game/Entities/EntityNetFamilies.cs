using System;
using System.Collections.Generic;
using System.Reflection;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    public partial class TurretNet : EntityNet
    {
        private static readonly AccessTools.FieldRef<DEN_Turret, bool> KnockedOver = AccessTools.FieldRefAccess<DEN_Turret, bool>("knockedOver");
        internal static bool IsKnockedOver(DEN_Turret t) => t != null && KnockedOver(t);

        private DEN_Turret _turret;
        private Quaternion _aim = Quaternion.identity;
        private bool _hasAim;

        internal bool DeathFx;
        private bool _extraSeen;
        private ENT_Hitbox[] _parts = Array.Empty<ENT_Hitbox>();
        private readonly bool[] _rdBroken = new bool[8];
        private readonly float[] _rdHp = new float[8];

        private static readonly AccessTools.FieldRef<ENT_Hitbox, bool> HitboxDestroyed = AccessTools.FieldRefAccess<ENT_Hitbox, bool>("destroyed");

        public override float SendRateHz => CarryActive ? 20f : 10f;

        protected override void OnBind()
        {
            _turret = Entity as DEN_Turret;
            try
            {
                var list = new List<ENT_Hitbox>();
                foreach (var hb in EntityKills.Hitboxes(Entity)) if (hb != null && hb.independentHealth) list.Add(hb);
                if (list.Count > 8) list.RemoveRange(8, list.Count - 8);
                _parts = list.ToArray();
            }
            catch (Exception e) { CtLog.Debug("[Entities] turret parts: " + e.Message); }
        }

        protected override void WriteExtra(BitWriter w)
        {
            bool has = _turret != null && _turret.turretGun != null;
            w.WriteBool(has);
            if (!has) return;
            w.WriteBool(_turret.active);
            w.WriteBool(KnockedOver(_turret));
            w.WriteRotation(_turret.turretGun.localRotation);
            w.WriteBool(_turret.prop != null && _turret.prop.stuck);
            w.WriteBool(DeathFx);
            w.WriteVarUInt((uint)_parts.Length);
            foreach (var hb in _parts)
            {
                bool broken = hb != null && HitboxDestroyed(hb);
                w.WriteBool(broken);
                w.WriteHalf(hb != null ? Mathf.Round(hb.health * 10f) / 10f : 0f);
            }
        }

        protected override void ReadExtra(BitReader r, double time)
        {
            if (!r.ReadBool()) return;
            bool active = r.ReadBool();
            bool knocked = r.ReadBool();
            var aim = r.ReadRotation();
            bool stuck = r.ReadBool();
            bool deathFx = r.ReadBool();
            uint count = r.ReadVarUInt();
            if (count > 8u) { r.MarkOverflow(); return; }
            int n = (int)count;
            var broken = _rdBroken; var hp = _rdHp;
            for (int i = 0; i < n; i++) { broken[i] = r.ReadBool(); hp[i] = r.ReadHalf(); }
            if (r.Overflow || _turret == null || HasAuthority) return;
            if (_turret.prop != null && !CarryActive) _turret.prop.stuck = stuck;
            KnockedOver(_turret) = knocked;
            _aim = aim; _hasAim = true;
            bool fx = _extraSeen;
            _extraSeen = true;
            try
            {
                using (Net.Suppress())
                {
                    if (active != _turret.active)
                    {
                        _turret.active = active;
                        (active ? _turret.activateEvent : _turret.deactivateEvent)?.Invoke();
                        if (fx) _turret.clipHandler?.PlaySound(active ? "turret:activate" : "turret:deactivate");
                    }
                    for (int i = 0; i < n && i < _parts.Length; i++)
                    {
                        var hb = _parts[i];
                        if (hb == null) continue;
                        hb.health = hp[i];
                        if (hb.healthStateEvents != null) foreach (var e in hb.healthStateEvents) e?.CheckEvent(hb);
                        if (broken[i] && !HitboxDestroyed(hb))
                        {
                            HitboxDestroyed(hb) = true;
                            hb.onDestroyEvent?.Invoke();
                            if (fx && !string.IsNullOrEmpty(hb.soundOnDestroy)) _turret.clipHandler?.PlaySound(hb.soundOnDestroy);
                            CtLog.Debug($"[Entities] {name}: part {hb.name} destroyed on the authority, replayed");
                        }
                    }
                    if (deathFx && !DeathFx)
                    {
                        DeathFx = true;
                        if (fx) _turret.clipHandler?.PlaySound("turret:pushover");
                        _turret.deathEvent?.Invoke();
                        CtLog.Debug($"[Entities] {name}: turret death replayed");
                    }
                }
            }
            catch (Exception e) { CtLog.Debug($"[Entities] turret state fx {name}: {e.Message}"); }
        }

        protected override void PuppetUpdate()
        {
            if (_turret != null && _hasAim && _turret.turretGun != null)
                _turret.turretGun.localRotation = Quaternion.Slerp(_turret.turretGun.localRotation, _aim, Mathf.Clamp01(Time.deltaTime * 15f));
        }

        private static readonly MethodInfo PlayTracerM = AccessTools.Method(typeof(DEN_Turret), "PlayTracer");

        internal void PlayShot()
        {
            if (_turret == null || _turret.turretBarrel == null) return;
            try
            {
                _turret.clipHandler?.PlaySound("turret:shoot");
                var barrel = _turret.turretBarrel;
                Vector3 end = Physics.Raycast(barrel.position, barrel.forward, out var hit, _turret.maxRange, _turret.shootMask)
                    ? hit.point : barrel.position + barrel.forward * _turret.maxRange;
                PlayTracerM?.Invoke(_turret, new object[] { barrel.position, end, 100f, true });
            }
            catch (Exception e) { CtLog.Debug("[Entities] turret shot fx: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(DEN_Turret), nameof(DEN_Turret.FixedUpdate))]
    internal static class TurretDeathPatch
    {
        private static void Prefix(DEN_Turret __instance, out bool __state) => __state = __instance != null && __instance.dead;

        private static void Postfix(DEN_Turret __instance, bool __state)
        {
            if (!Net.Active || __state || __instance == null || !__instance.dead) return;
            if (EntityNet.Of(__instance) is TurretNet net && net.HasAuthority && !net.DeathFx)
            {
                net.DeathFx = true;
                CtLog.Debug($"[Entities] {__instance.name}: knock-over death (deathEvent) on the authority");
            }
        }
    }

    public class SegmentedNet : EntityNet
    {
        private static readonly AccessTools.FieldRef<DEN_Hunter, bool> Frozen = AccessTools.FieldRefAccess<DEN_Hunter, bool>("frozen");
        private static readonly Action<DEN_Hunter> AnimateTendrils = PuppetCalls.Instance<DEN_Hunter>("AnimateTendrils");
        private static readonly Action<DEN_Hunter> AnimateMaterials = PuppetCalls.Instance<DEN_Hunter>("AnimateMaterials");
        private static readonly Action<float> SetScreenEffect = PuppetCalls.Static<float>(typeof(DEN_Hunter), "SetScreenEffect");

        private DEN_Hunter _hunter;
        public override bool AlwaysRelevant => true;
        protected override void OnBind() { _hunter = Entity as DEN_Hunter; }

        protected override void WriteExtra(BitWriter w) { w.WriteBool(_hunter != null && Frozen(_hunter)); }

        protected override void ReadExtra(BitReader r, double time)
        {
            bool f = r.ReadBool();
            if (_hunter != null && !HasAuthority) Frozen(_hunter) = f;
        }

        internal override void OnRelayedSound(string sound, float volume)
        {
            if (_hunter == null) return;
            var at = _hunter.transform.position;
            if (sound == _hunter.barkClipID) CL_CameraControl.ShakeAtPosition(at, _hunter.barkShakeMult, _hunter.barkShakeDistance);
            else if (sound == "hunter:collision" && _hunter.slamVolumeMult > 0f) CL_CameraControl.ShakeAtPosition(at, _hunter.slamShakeMult * volume / _hunter.slamVolumeMult, 15f);
        }

        protected override void PuppetUpdate()
        {
            if (_hunter == null) return;
            AnimateTendrils?.Invoke(_hunter);
            AnimateMaterials?.Invoke(_hunter);
            ShowNear(_hunter);
        }

        internal static void ShowNear(DEN_Hunter hunter)
        {
            var lp = ENT_Player.GetPlayer();
            if (lp == null || SetScreenEffect == null) return;
            float d = Vector3.Distance(lp.transform.position, hunter.transform.position);
            if (d < hunter.screenEffectDistance) SetScreenEffect(1f - d / hunter.screenEffectDistance);
        }
    }

    [HarmonyPatch(typeof(DEN_Hunter), "Movement")]
    internal static class HunterScreenEffectPatch
    {
        private static void Prefix(out float __state) => __state = DEN_Hunter.screenEffectAmount;

        private static void Postfix(DEN_Hunter __instance, float __state)
        {
            if (!Net.Active) return;
            DEN_Hunter.screenEffectAmount = __state;
            SegmentedNet.ShowNear(__instance);
        }
    }

    public class TickNet : EntityNet
    {
        internal static readonly AccessTools.FieldRef<DEN_Hopper_Tick, bool> IsAttached = AccessTools.FieldRefAccess<DEN_Hopper_Tick, bool>("isAttached");
        internal static readonly AccessTools.FieldRef<DEN_Hopper_Tick, GameEntity> AttachTarget = AccessTools.FieldRefAccess<DEN_Hopper_Tick, GameEntity>("attachTarget");

        private DEN_Hopper_Tick _tick;
        internal float PendingAttachUntil;

        public override float SendRateHz => 20f;
        protected override void OnBind() { _tick = Entity as DEN_Hopper_Tick; }

        public override bool CanTransferAuthority(byte requester) => false;

        internal static void DetachFromLocal()
        {
            var lp = ENT_Player.GetPlayer();
            foreach (var tick in FindObjectsByType<DEN_Hopper_Tick>(FindObjectsSortMode.None))
            {
                if (!IsAttached(tick) || AttachTarget(tick) != lp) continue;
                try { tick.Detach(); }
                catch (Exception e) { CtLog.Warn("[Entities] tick detach failed: " + e.Message); }
            }
        }

        protected override void Update()
        {
            base.Update();
            if (_tick == null || PendingAttachUntil <= 0f) return;
            if (Time.time > PendingAttachUntil) { PendingAttachUntil = 0f; return; }
            if (!HasAuthority || _tick.dead) return;
            PendingAttachUntil = 0f;
            var lp = ENT_Player.GetPlayer();
            if (lp == null || lp.dead) { Replicator.ReleaseAuthority(Id); return; }
            try { using (Net.Suppress()) _tick.Attach(lp); }
            catch (Exception e) { CtLog.Warn("[Entities] tick attach failed: " + e.Message); Replicator.ReleaseAuthority(Id); }
        }
    }
}
