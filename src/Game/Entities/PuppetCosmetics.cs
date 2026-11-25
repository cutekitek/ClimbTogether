using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    /// <summary>
    /// Swarms (DEN_BasicDenizen_Flier_Swarm): the root is replicated; the sub-objects (separate ENT_Hitbox objects)
    /// are a pure function of root velocity + Perlin noise, computed in the swarm's FixedUpdate, which puppets skip.
    /// The puppet runs the same formula every frame with the interpolated root velocity.
    /// </summary>
    public class SwarmNet : EntityNet
    {
        public override float SendRateHz => 10f;

        private static readonly FieldInfo ObjectsF = AccessTools.Field(typeof(DEN_BasicDenizen_Flier_Swarm), "swarmObjects");
        private static readonly Type ObjT = AccessTools.Inner(typeof(DEN_BasicDenizen_Flier_Swarm), "SwarmObject");
        private static readonly FieldInfo LocalPosF = ObjT != null ? AccessTools.Field(ObjT, "localPosition") : null;
        private static readonly FieldInfo HitboxF = ObjT != null ? AccessTools.Field(ObjT, "hitbox") : null;
        private static readonly FieldInfo FollowF = ObjT != null ? AccessTools.Field(ObjT, "followAmount") : null;
        private static readonly FieldInfo VelF = ObjT != null ? AccessTools.Field(ObjT, "velocity") : null;
        private static readonly FieldInfo ExpandF = ObjT != null ? AccessTools.Field(ObjT, "expand") : null;
        private static bool Ok => ObjectsF != null && LocalPosF != null && HitboxF != null && FollowF != null && VelF != null && ExpandF != null;

        private DEN_BasicDenizen_Flier_Swarm _swarm;
        protected override void OnBind() { _swarm = Entity as DEN_BasicDenizen_Flier_Swarm; }

        protected override void PuppetUpdate()
        {
            base.PuppetUpdate();
            if (_swarm == null || _swarm.dead || !Ok) return;
            if (!(ObjectsF.GetValue(_swarm) is IList list) || list.Count == 0) return;
            float dt = Time.deltaTime;
            var root = _swarm.transform;
            Vector3 rootVel = PuppetVelocity;
            Transform tgt = AI != null ? AI.target : null;
            bool close = tgt != null && Vector3.Distance(root.position, tgt.position) < 3f;
            var lp = ENT_Player.GetPlayer();
            bool tgtIsLocal = close && lp != null && (tgt == lp.transform || tgt.IsChildOf(lp.transform));
            for (int i = 0; i < list.Count; i++)
            {
                object o = list[i];
                if (o == null || !(HitboxF.GetValue(o) is ENT_Hitbox hb) || hb == null) continue;
                var ht = hb.transform;
                Vector3 local = (Vector3)LocalPosF.GetValue(o);
                float follow = (float)FollowF.GetValue(o);
                Vector3 vel = (Vector3)VelF.GetValue(o);
                float expand = (float)ExpandF.GetValue(o);

                float tt = Time.time * _swarm.swarmNoiseFrequency + i * _swarm.swarmNoiseFrequencyOffset;
                Vector3 noise = new Vector3(Mathf.PerlinNoise(tt + 10.026f, 0f) - 0.5f, Mathf.PerlinNoise(tt + 600f + 10.026f, 0f) - 0.5f,
                    Mathf.PerlinNoise(tt + 1500f + 10.026f, 0f) - 0.5f) * _swarm.swarmNoiseIntensity;
                Vector3 b = root.InverseTransformVector(rootVel * follow * _swarm.swarmFollowRate) + noise;
                vel = Vector3.Lerp(vel, b, dt);
                expand = Mathf.Lerp(expand, rootVel.magnitude * 0.1f + 1f + Mathf.Sin(Time.time + i * 0.2f) * 0.25f, dt);
                Vector3 b2 = root.TransformPoint(local * expand / _swarm.swarmTightness - vel);
                ht.position = Vector3.Lerp(ht.position, b2, dt * (follow + 1f) * 5f);
                Vector3 forward = rootVel;
                if (close) forward = (tgtIsLocal && lp.cam != null ? lp.cam.transform.position : tgt.position) - ht.position;
                if (rootVel.magnitude > 0.8f && forward != Vector3.zero)
                    ht.rotation = Quaternion.Lerp(ht.rotation, Quaternion.LookRotation(forward), dt * (i + 1) * 0.5f);
                VelF.SetValue(o, vel);
                ExpandF.SetValue(o, expand);
            }
        }
    }

    /// <summary>
    /// DEN_Teeth: the replicated transform is the navigation body; the visible model (<c>geoRoot</c>) is placed, rotated
    /// and animated by the private <c>Animation()</c>, which only runs inside the skipped Update. The puppet feeds it
    /// the interpolated velocity plus the replicated aggression/speed/lock flags and runs it every frame.
    /// </summary>
    public class TeethNet : SingletonNet
    {
        private static readonly AccessTools.FieldRef<DEN_Teeth, Vector3> Velocity = AccessTools.FieldRefAccess<DEN_Teeth, Vector3>("velocity");
        private static readonly AccessTools.FieldRef<DEN_Teeth, Vector3> RealVelocity = AccessTools.FieldRefAccess<DEN_Teeth, Vector3>("realVelocity");
        private static readonly AccessTools.FieldRef<DEN_Teeth, Vector3> LastObjectPosition = AccessTools.FieldRefAccess<DEN_Teeth, Vector3>("lastObjectPosition");
        private static readonly AccessTools.FieldRef<DEN_Teeth, float> DistanceToPlayer = AccessTools.FieldRefAccess<DEN_Teeth, float>("distanceToPlayer");
        private static readonly AccessTools.FieldRef<DEN_Teeth, float> SpeedMult = AccessTools.FieldRefAccess<DEN_Teeth, float>("speedMult");
        private static readonly AccessTools.FieldRef<DEN_Teeth, bool> Charging = AccessTools.FieldRefAccess<DEN_Teeth, bool>("charging");
        private static readonly AccessTools.FieldRef<DEN_Teeth, bool> Locked = AccessTools.FieldRefAccess<DEN_Teeth, bool>("locked");
        private static readonly AccessTools.FieldRef<DEN_Teeth, bool> SnapGeo = AccessTools.FieldRefAccess<DEN_Teeth, bool>("snapGeo");
        private static readonly AccessTools.FieldRef<DEN_Teeth, bool> LockAI = AccessTools.FieldRefAccess<DEN_Teeth, bool>("lockAI");
        private static readonly Action<DEN_Teeth> Animate = MakeAnimate();

        private static Action<DEN_Teeth> MakeAnimate()
        {
            var m = AccessTools.Method(typeof(DEN_Teeth), "Animation");
            if (m == null) return null;
            try { return (Action<DEN_Teeth>)Delegate.CreateDelegate(typeof(Action<DEN_Teeth>), m); }
            catch { return t => m.Invoke(t, null); }
        }

        private DEN_Teeth _teeth;
        private bool _hasExtra, _repLockAI;

        protected override void OnBind() { _teeth = Entity as DEN_Teeth; }

        protected override void WriteExtra(BitWriter w)
        {
            var t = _teeth;
            w.WriteBool(t != null);
            if (t == null) return;
            w.WriteHalf(t.aggression); w.WriteHalf(t.aggressionMult); w.WriteHalf(SpeedMult(t));
            w.WriteBool(Locked(t)); w.WriteBool(SnapGeo(t)); w.WriteBool(Charging(t)); w.WriteBool(LockAI(t));
        }

        protected override void ReadExtra(BitReader r, double time)
        {
            if (!r.ReadBool()) return;
            float aggr = r.ReadHalf(), mult = r.ReadHalf(), speed = r.ReadHalf();
            bool locked = r.ReadBool(), snap = r.ReadBool(), charging = r.ReadBool(), lockAI = r.ReadBool();
            if (_teeth == null || HasAuthority || r.Overflow) return;
            _teeth.aggression = aggr; _teeth.aggressionMult = mult; SpeedMult(_teeth) = speed;
            Locked(_teeth) = locked; SnapGeo(_teeth) = snap; Charging(_teeth) = charging; _repLockAI = lockAI;
            _hasExtra = true;
        }

        protected override void PuppetUpdate()
        {
            var t = _teeth;
            if (t == null || t.dead || Animate == null || !_hasExtra || _repLockAI || t.geoRoot == null) return;
            float dt = Time.deltaTime;
            if (dt <= 0f) return;
            Vector3 geo = t.geoRoot.transform.position;
            RealVelocity(t) = (geo - LastObjectPosition(t)) / dt;
            LastObjectPosition(t) = geo;
            Velocity(t) = PuppetVelocity;
            var lp = ENT_Player.GetPlayer();
            DistanceToPlayer(t) = lp != null ? Vector3.Distance(lp.transform.position, t.transform.position) : 1000f;
            if (CL_GameManager.gMan != null && CL_GameManager.gMan.isPaused) return;
            Animate(t);
        }
    }

    /// <summary>
    /// DEN_Face: the head is replicated; the body segments follow a position history that the skipped
    /// FixedUpdate/Update maintain. The puppet rebuilds the history from the interpolated head, animates the segments,
    /// drives the bite/distance animator parameters and the local player's screen effect.
    /// </summary>
    public class FaceNet : SingletonNet
    {
        private static readonly AccessTools.FieldRef<DEN_Face, float> HeadDistance = AccessTools.FieldRefAccess<DEN_Face, float>("headDistance");
        private static readonly AccessTools.FieldRef<DEN_Face, List<Transform>> Segments = AccessTools.FieldRefAccess<DEN_Face, List<Transform>>("segments");
        private static readonly FieldInfo VelocityMultF = AccessTools.Field(typeof(DenizenMovement_SteeringVehicle), "velocityMult");
        private static readonly MethodInfo UpdateSegmentsM = AccessTools.Method(typeof(DEN_Face), "UpdateSegments");
        private static readonly MethodInfo AnimateSegmentsM = AccessTools.Method(typeof(DEN_Face), "AnimateSegments");
        private static readonly MethodInfo SetScreenEffectM = AccessTools.Method(typeof(DEN_Face), "SetScreenEffect");

        private DEN_Face _face;
        private bool _hasExtra, _repActive;
        private float _repVelMult = 1f, _repHeadDistance = 100f;

        protected override void OnBind() { _face = Entity as DEN_Face; }

        protected override void WriteExtra(BitWriter w)
        {
            var f = _face;
            w.WriteBool(f != null);
            if (f == null) return;
            float vm = 1f;
            if (f.movementModule != null && VelocityMultF != null) { try { vm = (float)VelocityMultF.GetValue(f.movementModule); } catch { } }
            w.WriteBool(f.active); w.WriteHalf(vm); w.WriteHalf(Mathf.Min(HeadDistance(f), 60000f));
        }

        protected override void ReadExtra(BitReader r, double time)
        {
            if (!r.ReadBool()) return;
            bool active = r.ReadBool();
            float vm = r.ReadHalf(), hd = r.ReadHalf();
            if (_face == null || HasAuthority || r.Overflow) return;
            _repActive = active; _repVelMult = vm; _repHeadDistance = hd; _hasExtra = true;
        }

        protected override void PuppetUpdate()
        {
            var f = _face;
            if (f == null || f.dead || !_hasExtra) return;
            f.active = _repActive;
            if (!_repActive) return;
            HeadDistance(f) = _repHeadDistance;
            if (f.movementModule != null && VelocityMultF != null) { try { VelocityMultF.SetValue(f.movementModule, _repVelMult); } catch { } }
            var segs = Segments(f);
            if (segs == null) return;
            UpdateSegmentsM?.Invoke(f, null);
            AnimateSegmentsM?.Invoke(f, null);

            if (f.animator != null)
            {
                var tgt = AI != null ? AI.target : null;
                bool biting = tgt != null && Vector3.Angle(tgt.position - f.transform.position, f.transform.forward) < 30f && _repHeadDistance < 15f;
                f.animator.SetBool("Biting", biting);
                if (f.animationBlendCurve != null && f.animationBlendDistance > 0f)
                    f.animator.SetFloat("DistanceBlend", f.animationBlendCurve.Evaluate(_repHeadDistance / f.animationBlendDistance));
            }

            var lp = ENT_Player.GetPlayer();
            if (lp == null || SetScreenEffectM == null || f.screenEffectDistance <= 0f) return;
            Vector3 p = lp.transform.position;
            float d = Vector3.Distance(f.transform.position, p) / 2f;
            for (int i = 0; i < segs.Count; i += 3) if (segs[i] != null) d = Mathf.Min(d, Vector3.Distance(segs[i].position, p));
            if (d < f.screenEffectDistance) SetScreenEffectM.Invoke(null, new object[] { 1f - d / f.screenEffectDistance });
        }
    }
}
