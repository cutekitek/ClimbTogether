using System;
using System.Collections.Generic;
using System.Reflection;
using ClimbTogether.Game.Players;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    /// <summary>
    /// Steered projectiles: Projectile_Boomerang (the scissors artifact's throw, "Projectile_Scissors"),
    /// Projectile_ReturnRebar and Projectile_Homing(+_Rocket).
    /// <para>Vanilla steers them from THIS machine's player: Projectile_Boomerang.ReturnUpdate follows
    /// ENT_Player.playerObject's camera ray, returns to ENT_Player.playerObject and, within 1.5 m, clones hitItem into
    /// that player's hand; Projectile_ReturnRebar does the same; Projectile_Homing re-runs its own target scan. A
    /// replica (another peer's projectile, created by <see cref="ProjectileSync"/>) therefore chased the observer, and
    /// because replicas carry no hitItem the catch threw a NullReferenceException every frame, so it never ended
    /// (play-test: "scissors lock onto other players and pursue them indefinitely").</para>
    /// <para>Fix: the shooter streams the pose (<see cref="ProjectilePoseMsg"/>, 20 Hz) and an end event
    /// (<see cref="ProjectileEndMsg"/>); replicas skip their vanilla Update and follow the stream
    /// (<see cref="ProjectileReplicaDriver"/>). A player-fired homing projectile never picks a player (local or proxy)
    /// as its target (<see cref="SkipCandidate"/>, used by the session CheckForTarget).</para>
    /// </summary>
    public static class ProjectileSteering
    {
        public static int PosesSent, EndsSent, ReplicasEnded, ReplicasTimedOut, PlayerTargetsSkipped;

        private static readonly AccessTools.FieldRef<Projectile, GameEntity> SourceEntity = AccessTools.FieldRefAccess<Projectile, GameEntity>("sourceEntity");

        public static bool IsSteered(Projectile p) => p is Projectile_Boomerang || p is Projectile_ReturnRebar || p is Projectile_Homing;

        internal static bool IsSteeredType(Type t) =>
            typeof(Projectile_Boomerang).IsAssignableFrom(t) || typeof(Projectile_ReturnRebar).IsAssignableFrom(t) || typeof(Projectile_Homing).IsAssignableFrom(t);

        /// <summary>
        /// Target scan of an AITargetComponent owned by <paramref name="self"/>: a projectile fired by a player (local
        /// or remote) must not home in on any player — the local ENT_Player or a remote player's proxy.
        /// </summary>
        internal static bool SkipCandidate(Transform self, Transform candidate)
        {
            if (self == null || candidate == null) return false;
            var p = self.GetComponent<Projectile>();
            if (p == null) return false;
            var src = SourceEntity(p);
            bool playerShot = src != null && (src is ENT_Player || AIPlayer.ForEntity(src) != null);
            if (!playerShot) return false;
            if (candidate.GetComponent<ENT_Player>() != null || candidate.GetComponent<RemotePlayerProxy>() != null || AIPlayer.ForTransform(candidate) != null)
            {
                PlayerTargetsSkipped++;
                return true;
            }
            return false;
        }

        /// <summary>Lifecycle log: Info for thrown artifacts (boomerang / return rebar), Debug for homing shots (turret rockets fire often).</summary>
        internal static void Log(Component c, string msg)
        {
            if (c != null && c.GetComponent<Projectile_Homing>() != null) CtLog.Debug(msg);
            else CtLog.Info(msg);
        }

        public static string Describe() =>
            $"steered poses sent {PosesSent} ends sent {EndsSent} | replicas ended {ReplicasEnded} timed out {ReplicasTimedOut} | player targets skipped {PlayerTargetsSkipped}";
    }

    /// <summary>Shooter side: streams the pose of a steered projectile and announces its end.</summary>
    public sealed class ProjectilePoseStreamer : MonoBehaviour
    {
        public uint Seq;
        private float _next, _born;
        private int _sent;
        private const float Interval = 0.05f;

        private void Awake() { _born = Time.time; }

        private void LateUpdate()
        {
            if (!Net.Active || Time.unscaledTime < _next) return;
            _sent++;
            _next = Time.unscaledTime + Interval;
            var t = transform;
            ushort lvl = LevelSpace.ToLocal(t.position, out var local);
            Net.Send(new ProjectilePoseMsg { Seq = Seq, Time = Net.Time, Level = lvl, LocalPos = local, LocalRot = LevelSpace.RotToLocal(lvl, t.rotation) },
                Target.Others, Delivery.Unreliable);
            ProjectileSteering.PosesSent++;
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

    /// <summary>Replica side: follows the shooter's pose stream (interpolated in shared session time).</summary>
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
        /// <summary>No pose for this long: the shooter is gone or never streamed (older build) → remove the replica.</summary>
        private const float Timeout = 3f;

        private void Awake() { _lastPose = _born = Time.time; }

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

    /// <summary>Replicas of steered projectiles never run their vanilla Update (steering, catching, lifetime).</summary>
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
