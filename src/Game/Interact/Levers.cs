using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    public static class Levers
    {
        private static readonly AccessTools.FieldRef<CL_HoldLever, float> TargetAngle = AccessTools.FieldRefAccess<CL_HoldLever, float>("targetAngle");
        private static readonly AccessTools.FieldRef<CL_HoldLever, float> LastAngle = AccessTools.FieldRefAccess<CL_HoldLever, float>("lastAngle");
        private static readonly AccessTools.FieldRef<CL_HoldLever, float> Velocity = AccessTools.FieldRefAccess<CL_HoldLever, float>("angleVelocity");
        private static readonly AccessTools.FieldRef<CL_HoldButton, List<ENT_Player.Hand>> Hands = AccessTools.FieldRefAccess<CL_HoldButton, List<ENT_Player.Hand>>("hands");

        private const float CatchUpSeconds = 0.12f;

        private static readonly Dictionary<CL_HoldLever, (float angle, float at)> _remote = new Dictionary<CL_HoldLever, (float, float)>();
        private static readonly Dictionary<NetId, (CL_HoldLever lv, float sent, float still)> _streams = new Dictionary<NetId, (CL_HoldLever, float, float)>();

        public static int Streamed, Settled;

        public static void Reset() { _remote.Clear(); _streams.Clear(); }
        internal static void Prune() => InteractScope.PruneDestroyed(_remote);

        internal static void SetRemote(CL_HoldLever lv, float angle)
        {
            if (lv == null) return;
            _remote[lv] = (angle, Time.time);
        }

        internal static bool RecentlyDriven(CL_HoldLever lv, float within) =>
            lv != null && _remote.TryGetValue(lv, out var r) && Time.time - r.at < within;

        internal static void LocalGrab(CL_HoldLever lv) => _remote.Remove(lv);

        internal static void LocalRelease(CL_HoldLever lv)
        {
            if (lv == null || !Net.IsClient) return;
            float a = GameFields.HoldLeverAngle(lv);
            Stop(lv, a);
            SetRemote(lv, a);
        }

        internal static void RemoteRelease(CL_HoldLever lv)
        {
            if (lv == null || !Net.IsHost || !_remote.TryGetValue(lv, out var r)) return;
            _remote.Remove(lv);
            Stop(lv, r.angle);
            Settled++;
        }

        private static void Stop(CL_HoldLever lv, float angle)
        {
            lv.ForceAngle(angle);
            LastAngle(lv) = angle;
            Velocity(lv) = 0f;
        }

        internal static bool BeforeUpdate(CL_HoldLever lv, out float velocity)
        {
            velocity = 0f;
            if (!Net.Active || lv == null || !_remote.TryGetValue(lv, out var r)) return false;
            var hands = Hands(lv);
            if (hands != null && hands.Count > 0) return false;
            velocity = Velocity(lv);
            float cur = GameFields.HoldLeverAngle(lv);
            float speed = Mathf.Max(lv.maxDegreesPerSecond, Mathf.Abs(r.angle - cur) / CatchUpSeconds);
            float next = Mathf.MoveTowards(cur, r.angle, speed * Time.deltaTime);
            GameFields.HoldLeverAngle(lv) = next;
            TargetAngle(lv) = next;
            Velocity(lv) = 0f;
            return true;
        }

        internal static void AfterUpdate(CL_HoldLever lv, float velocity) => Velocity(lv) = velocity;


        internal static void Track(NetId id, CL_HoldLever lv)
        {
            if (!Net.IsHost || lv == null || _streams.ContainsKey(id)) return;
            _streams[id] = (lv, GameFields.HoldLeverAngle(lv), 0f);
        }

        internal static void TickHost(float step)
        {
            if (!Net.IsHost || _streams.Count == 0) return;
            List<NetId> done = null;
            var keys = new List<NetId>(_streams.Keys);
            foreach (var id in keys)
            {
                var s = _streams[id];
                if (s.lv == null) { (done ?? (done = new List<NetId>())).Add(id); continue; }
                float a = GameFields.HoldLeverAngle(s.lv);
                bool held = Clickables.HolderOf(id, out var holder);
                var target = held && holder != Net.LocalPeer ? Target.AllExcept(holder) : Target.Others;
                if (Mathf.Abs(a - s.sent) > 0.05f)
                {
                    Streamed++;
                    Net.Send(new LeverAngle { Id = id, Angle = a }, target, Delivery.Unreliable);
                    _streams[id] = (s.lv, a, 0f);
                    continue;
                }
                s.still += step;
                if (!held && s.still >= 1f)
                {
                    Net.Send(new LeverAngle { Id = id, Angle = a }, Target.Others);
                    (done ?? (done = new List<NetId>())).Add(id);
                    continue;
                }
                _streams[id] = s;
            }
            if (done != null) foreach (var id in done) _streams.Remove(id);
        }

        public static string Describe() => $"levers remote={_remote.Count} streams={_streams.Count} streamed={Streamed} settled={Settled}";
    }
}
