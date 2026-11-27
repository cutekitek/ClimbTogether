using System;
using System.Collections.Generic;
using System.Reflection;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    /// <summary>
    /// DEN_Turret: gun aim (local rotation), active, knocked over, prop stuck. Shots are <see cref="TurretShotMsg"/>
    /// events. Carrying by a client: see TurretCarry.cs.
    /// </summary>
    public partial class TurretNet : EntityNet
    {
        private static readonly AccessTools.FieldRef<DEN_Turret, bool> KnockedOver = AccessTools.FieldRefAccess<DEN_Turret, bool>("knockedOver");
        internal static bool IsKnockedOver(DEN_Turret t) => t != null && KnockedOver(t);

        private DEN_Turret _turret;
        private Quaternion _aim = Quaternion.identity;
        private bool _hasAim;

        public override float SendRateHz => CarryActive ? 20f : 10f;

        protected override void OnBind() { _turret = Entity as DEN_Turret; }

        protected override void WriteExtra(BitWriter w)
        {
            bool has = _turret != null && _turret.turretGun != null;
            w.WriteBool(has);
            if (!has) return;
            w.WriteBool(_turret.active);
            w.WriteBool(KnockedOver(_turret));
            w.WriteRotation(_turret.turretGun.localRotation);
            w.WriteBool(_turret.prop != null && _turret.prop.stuck);
        }

        protected override void ReadExtra(BitReader r, double time)
        {
            if (!r.ReadBool()) return;
            bool active = r.ReadBool();
            bool knocked = r.ReadBool();
            var aim = r.ReadRotation();
            bool stuck = r.ReadBool();
            if (_turret == null || HasAuthority) return;
            if (_turret.prop != null && !CarryActive) _turret.prop.stuck = stuck;
            _turret.active = active;
            KnockedOver(_turret) = knocked;
            _aim = aim; _hasAim = true;
        }

        protected override void PuppetUpdate()
        {
            if (_turret != null && _hasAim && _turret.turretGun != null)
                _turret.turretGun.localRotation = Quaternion.Slerp(_turret.turretGun.localRotation, _aim, Mathf.Clamp01(Time.deltaTime * 15f));
            // DEN_GantryTurret: the head aim comes from AimSegments; its "eyes" spin while it hunts (vanilla Update,
            // cosmetic, run locally from the replicated target)
            if (Entity is DEN_GantryTurret g && g.eyes != null && AI != null && AI.target != null && !g.dead)
                foreach (var eye in g.eyes)
                    if (eye != null && !DG.Tweening.DOTween.IsTweening(eye))
                        DG.Tweening.ShortcutExtensions.DOLocalRotate(eye, new Vector3(0f, 0f, UnityEngine.Random.Range(-90, 90)), UnityEngine.Random.Range(0.5f, 1.5f));
        }

        private static readonly MethodInfo PlayTracerM = AccessTools.Method(typeof(DEN_Turret), "PlayTracer");

        /// <summary>Puppet presentation of a shot: sound + tracer along the barrel (no damage).</summary>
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

    /// <summary>DEN_Hunter: head pose + frozen; segments follow the head (UT_SegmentTrail), tendrils animate locally.</summary>
    public class SegmentedNet : EntityNet
    {
        private static readonly AccessTools.FieldRef<DEN_Hunter, bool> Frozen = AccessTools.FieldRefAccess<DEN_Hunter, bool>("frozen");
        private static readonly MethodInfo AnimateTendrils = AccessTools.Method(typeof(DEN_Hunter), "AnimateTendrils");
        private static readonly MethodInfo AnimateMaterials = AccessTools.Method(typeof(DEN_Hunter), "AnimateMaterials");
        private static readonly MethodInfo SetScreenEffect = AccessTools.Method(typeof(DEN_Hunter), "SetScreenEffect");

        private DEN_Hunter _hunter;
        public override bool AlwaysRelevant => true;
        protected override void OnBind() { _hunter = Entity as DEN_Hunter; }

        protected override void WriteExtra(BitWriter w) { w.WriteBool(_hunter != null && Frozen(_hunter)); }

        protected override void ReadExtra(BitReader r, double time)
        {
            bool f = r.ReadBool();
            if (_hunter != null && !HasAuthority) Frozen(_hunter) = f;
        }

        protected override void PuppetUpdate()
        {
            if (_hunter == null) return;
            AnimateTendrils?.Invoke(_hunter, null);
            AnimateMaterials?.Invoke(_hunter, null);
            var lp = ENT_Player.GetPlayer();
            if (lp != null && SetScreenEffect != null)
            {
                float d = Vector3.Distance(lp.transform.position, _hunter.transform.position);
                if (d < _hunter.screenEffectDistance) SetScreenEffect.Invoke(null, new object[] { 1f - d / _hunter.screenEffectDistance });
            }
        }
    }

    /// <summary>
    /// DEN_Hopper_Tick: when a host tick lands on a remote player's proxy, authority moves to that player
    /// (<see cref="TickAttachMsg"/>), who attaches it to the local camera and runs the drain; detaching gives
    /// authority back to the host.
    /// </summary>
    public class TickNet : EntityNet
    {
        internal static readonly AccessTools.FieldRef<DEN_Hopper_Tick, bool> IsAttached = AccessTools.FieldRefAccess<DEN_Hopper_Tick, bool>("isAttached");
        internal static readonly AccessTools.FieldRef<DEN_Hopper_Tick, GameEntity> AttachTarget = AccessTools.FieldRefAccess<DEN_Hopper_Tick, GameEntity>("attachTarget");

        private DEN_Hopper_Tick _tick;
        internal float PendingAttachUntil;
        public byte AttachedPeer { get; private set; } = NetConst.InvalidPeer;

        public override float SendRateHz => 20f;
        protected override void OnBind() { _tick = Entity as DEN_Hopper_Tick; }

        /// <summary>Victim side: the host asked us to attach; authority may arrive before or after the message.</summary>
        public override bool CanTransferAuthority(byte requester) => Authority == NetConst.HostPeer;

        protected override void WriteExtra(BitWriter w)
        {
            byte peer = NetConst.InvalidPeer;
            if (_tick != null && IsAttached(_tick)) peer = Net.LocalPeer;
            w.WriteByte(peer);
        }

        protected override void ReadExtra(BitReader r, double time) { AttachedPeer = r.ReadByte(); }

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
