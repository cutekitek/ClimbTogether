using System;
using System.Collections.Generic;
using System.Reflection;
using ClimbTogether.Game.Players;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    public static class ProjectileSteering
    {
        public static int PosesSent, EndsSent, ReplicasEnded, ReplicasTimedOut, PlayerTargetsSkipped;


        public static bool IsSteered(Projectile p) => p is Projectile_Boomerang || p is Projectile_ReturnRebar || p is Projectile_Homing || p is Projectile_Grapple;

        internal static bool IsSteeredType(Type t) =>
            typeof(Projectile_Boomerang).IsAssignableFrom(t) || typeof(Projectile_ReturnRebar).IsAssignableFrom(t) || typeof(Projectile_Homing).IsAssignableFrom(t)
            || typeof(Projectile_Grapple).IsAssignableFrom(t);

        internal static bool SkipCandidate(Transform self, Transform candidate)
        {
            if (self == null || candidate == null) return false;
            var p = self.GetComponent<Projectile>();
            if (p == null) return false;
            var src = GameFields.ProjectileSource(p);
            bool playerShot = src != null && (src is ENT_Player || AIPlayer.ForEntity(src) != null);
            if (!playerShot) return false;
            if (candidate.GetComponent<ENT_Player>() != null || candidate.GetComponent<RemotePlayerProxy>() != null || AIPlayer.ForTransform(candidate) != null)
            {
                PlayerTargetsSkipped++;
                return true;
            }
            return false;
        }

        internal static void Log(Component c, string msg)
        {
            if (c != null && c.GetComponent<Projectile_Homing>() != null) CtLog.Debug(msg);
            else CtLog.Info(msg);
        }

        public static string Describe() =>
            $"steered poses sent {PosesSent} ends sent {EndsSent} | replicas ended {ReplicasEnded} timed out {ReplicasTimedOut} | player targets skipped {PlayerTargetsSkipped} | grapple tethers {GrappleTether.TetherCount}";
    }

    public sealed class ProjectilePoseStreamer : MonoBehaviour
    {
        public uint Seq;
        private float _next, _born;
        private int _sent;
        private const float Interval = 0.05f, IdleInterval = 0.5f;
        private ushort _lastLvl;
        private Vector3 _lastPos;
        private Quaternion _lastRot;
        private bool _lastTethered, _lastStuck, _hasLast, _settled;
        private float _lastSentAt;

        private void Awake() { _born = Time.time; }

        private void LateUpdate()
        {
            if (!Net.Active || Time.unscaledTime < _next) return;
            _next = Time.unscaledTime + Interval;
            var t = transform;
            ushort lvl = LevelSpace.ToLocal(t.position, out var local);
            var rot = LevelSpace.RotToLocal(lvl, t.rotation);
            bool tethered = GrappleTether.HeldByLocalGun(this), stuck = RebarStuck(this);
            bool same = _hasLast && lvl == _lastLvl && (local - _lastPos).sqrMagnitude < 1e-4f && Quaternion.Angle(rot, _lastRot) < 0.5f
                        && tethered == _lastTethered && stuck == _lastStuck;
            if (same && _settled && Time.unscaledTime - _lastSentAt < IdleInterval) return;
            _settled = same;
            _hasLast = true; _lastLvl = lvl; _lastPos = local; _lastRot = rot; _lastTethered = tethered; _lastStuck = stuck; _lastSentAt = Time.unscaledTime;
            _sent++;
            Net.Send(new ProjectilePoseMsg { Seq = Seq, Time = Net.Time, Level = lvl, LocalPos = local, LocalRot = rot, Tethered = tethered, Stuck = stuck },
                Target.Others, Delivery.Unreliable);
            ProjectileSteering.PosesSent++;
        }

        private static bool RebarStuck(Component c)
        {
            var rr = c.GetComponent<Projectile_ReturnRebar>();
            return rr != null && rr.hitRootObject != null && rr.hitRootObject.activeSelf;
        }

        private void OnDestroy()
        {
            if (!Net.Active) return;
            ushort lvl = LevelSpace.ToLocal(transform.position, out var local);
            ProjectileSteering.Log(this, $"[Entities] steered projectile {name} #{Seq} ended after {Time.time - _born:0.0} s ({_sent} poses), last at lvl {lvl} ({local.x:0.0},{local.y:0.0},{local.z:0.0})");
            try { Net.Send(new ProjectileEndMsg { Seq = Seq }, Target.Others, Delivery.Reliable); ProjectileSteering.EndsSent++; }
            catch (Exception e) { CtLog.Debug("[Entities] projectile end: " + e.Message); }
        }
    }

    public sealed class ProjectileReplicaDriver : MonoBehaviour
    {
        private struct Pose { public ushort Level; public Vector3 Pos; public Quaternion Rot; }

        private static Pose LerpPose(in Pose a, in Pose b, float t)
        {
            if (a.Level != b.Level) return t < 0.5f ? a : b;
            return new Pose { Level = b.Level, Pos = Vector3.LerpUnclamped(a.Pos, b.Pos, t), Rot = Quaternion.Slerp(a.Rot, b.Rot, Mathf.Clamp01(t)) };
        }

        private readonly SnapshotBuffer<Pose> _buf = new SnapshotBuffer<Pose>(LerpPose, 16);
        private float _lastPose, _born;
        private int _poses;
        private float _closestLocal = float.MaxValue;
        private const float Timeout = 3f, GrowRate = 8f;
        private Projectile _projectile;
        private Projectile_ReturnRebar _spear;

        private void Awake()
        {
            _lastPose = _born = Time.time;
            _projectile = GetComponent<Projectile>();
            _spear = _projectile as Projectile_ReturnRebar;
            if (_spear != null && _spear.recoveryRootObject != null) _spear.recoveryRootObject.SetActive(false);
        }

        private void UpdateScale()
        {
            if (_projectile == null) return;
            var full = GameFields.ProjectileFullScale(_projectile);
            if (full == Vector3.zero) return;
            bool stuck = _spear != null && _spear.hitRootObject != null && _spear.hitRootObject.activeSelf;
            transform.localScale = stuck ? Vector3.one : Vector3.Lerp(full * _projectile.startScaleMult, full, (Time.time - _born) * GrowRate);
        }

        internal void Push(in ProjectilePoseMsg m)
        {
            _buf.Push(m.Time, new Pose { Level = m.Level, Pos = m.LocalPos, Rot = m.LocalRot });
            _lastPose = Time.time;
            _poses++;
        }

        private void LateUpdate()
        {
            if (Time.time - _lastPose > Timeout)
            {
                ProjectileSteering.ReplicasTimedOut++;
                ProjectileSteering.Log(this, $"[Entities] steered replica {name}: no pose for {Timeout:0} s, removed");
                Destroy(gameObject);
                return;
            }
            UpdateScale();
            if (!_buf.SampleNow(out var s) || !LevelSpace.TryToWorld(s.Level, s.Pos, out var world)) return;
            transform.SetPositionAndRotation(world, LevelSpace.RotToWorld(s.Level, s.Rot));
            var lp = ENT_Player.GetPlayer();
            if (lp != null) _closestLocal = Mathf.Min(_closestLocal, Vector3.Distance(lp.transform.position, world));
        }

        private void OnDestroy()
        {
            if (!Net.Active) return;
            ushort lvl = LevelSpace.ToLocal(transform.position, out var local);
            ProjectileSteering.Log(this, $"[Entities] steered replica {name} ended after {Time.time - _born:0.0} s: {_poses} poses, last at lvl {lvl} ({local.x:0.0},{local.y:0.0},{local.z:0.0}), closest to the local player {(_closestLocal == float.MaxValue ? -1f : _closestLocal):0.0} m");
        }
    }

    [HarmonyPatch]
    internal static class SteeredReplicaUpdatePatch
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            foreach (var t in EntityFamilies.GameTypes())
            {
                if (!typeof(Projectile).IsAssignableFrom(t) || !ProjectileSteering.IsSteeredType(t)) continue;
                var m = AccessTools.DeclaredMethod(t, "Update", Type.EmptyTypes);
                if (m != null && !m.IsAbstract) yield return m;
            }
        }

        private static bool Prefix(Projectile __instance) => !Net.Active || __instance == null || __instance.GetComponent<ProjectileReplicaDriver>() == null;
    }
}
