using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    public static class MoverPhase
    {
        private sealed class Entry { public NetId Id; public UT_PathMover Mover; public float Next; }

        private static readonly Dictionary<NetId, Entry> _byId = new Dictionary<NetId, Entry>();
        public static int Sent, Nudges, Snaps;
        private const float Period = 3f;

        public static void Init() => Net.On<MoverPhaseMsg>(OnMsg);

        public static void Reset() => _byId.Clear();

        public static void OnLevelIndexed(ushort level, Transform root)
        {
            if (root == null) return;
            int n = 0;
            foreach (var m in root.GetComponentsInChildren<UT_PathMover>(true))
            {
                if (m == null || !m.loop || m.moveObject == null || m.pathPoints == null || m.pathPoints.Count < 2 || Lifts.IsLiftMover(m)) continue;
                if (!StaticIds.TryGet(m.transform, out var id) || !id.IsStatic) continue;
                _byId[id] = new Entry { Id = id, Mover = m, Next = Time.time + 0.5f + 0.1f * n++ };
            }
            if (n > 0) CtLog.Debug($"[MoverPhase] level {level}: {n} looping movers");
        }

        public static void OnLevelForgotten(ushort level)
        {
            ushort key = NetId.LevelInstanceKey(level);
            var rm = new List<NetId>();
            foreach (var id in _byId.Keys) if (id.LevelInstance == key) rm.Add(id);
            foreach (var id in rm) _byId.Remove(id);
        }

        internal static void TickHost()
        {
            if (!Net.IsHost || _byId.Count == 0) return;
            float now = Time.time;
            foreach (var e in _byId.Values)
            {
                var m = e.Mover;
                if (m == null || now < e.Next || !m.gameObject.activeInHierarchy) continue;
                e.Next = now + Period;
                Sent++;
                Net.Send(new MoverPhaseMsg
                {
                    Id = e.Id, Active = m.active, Index = (byte)Mathf.Clamp(Lifts.PointIndex(m), 0, 255), Forward = Lifts.Forward(m),
                    Lerp = Lifts.Lerp(m), Wait = Lifts.Wait(m),
                }, Target.Others, Delivery.Unreliable);
            }
        }

        private static void OnMsg(MoverPhaseMsg msg, MessageContext ctx)
        {
            if (Net.IsHost || !ctx.FromHost || !_byId.TryGetValue(msg.Id, out var e) || e.Mover == null) return;
            var m = e.Mover;
            if (msg.Index >= m.pathPoints.Count) return;
            if (Lifts.PointIndex(m) == msg.Index && Lifts.Forward(m) == msg.Forward && m.active == msg.Active)
            {
                if (Mathf.Abs(Lifts.Lerp(m) - msg.Lerp) > 0.05f || Mathf.Abs(Lifts.Wait(m) - msg.Wait) > 0.25f)
                {
                    Lifts.Lerp(m) = Mathf.Clamp01(msg.Lerp);
                    Lifts.Wait(m) = msg.Wait;
                    Nudges++;
                }
                return;
            }
            Lifts.Snap(m, msg.Index, msg.Forward, msg.Active, msg.Lerp, msg.Wait);
            Snaps++;
            if (Snaps <= 20) CtLog.Info($"[MoverPhase] '{m.name}' snapped to the host's phase (segment {msg.Index}, lerp {msg.Lerp:F2})");
        }

        public static string Describe() => $"movers {_byId.Count} sent {Sent} nudges {Nudges} snaps {Snaps}";
    }

    [NetMessage(MsgIds.InteractBase + 63, HostOnly = true, RateLimit = 120)]
    public struct MoverPhaseMsg : INetMessage
    {
        public NetId Id; public bool Active; public byte Index; public bool Forward; public float Lerp; public float Wait;
        public void Write(BitWriter w) { Id.Write(w); w.WriteBool(Active); w.WriteByte(Index); w.WriteBool(Forward); w.WriteHalf(Lerp); w.WriteHalf(Wait); }
        public void Read(BitReader r) { Id = NetId.Read(r); Active = r.ReadBool(); Index = r.ReadByte(); Forward = r.ReadBool(); Lerp = r.ReadHalf(); Wait = r.ReadHalf(); }
    }

    public sealed class MoverPhaseModule : CtModule
    {
        public override string Name => "MoverPhase";
        public override int Order => 37;

        public override void Init()
        {
            MoverPhase.Init();
            StaticIds.LevelIndexed += (lvl, root) => { try { MoverPhase.OnLevelIndexed(lvl, root); } catch (Exception e) { CtLog.Warn("[MoverPhase] " + e.Message); } };
            StaticIds.LevelForgotten += MoverPhase.OnLevelForgotten;
        }

        public override void Update() => MoverPhase.TickHost();
        public override void OnSceneLoaded(string sceneName)
        {
            MoverPhase.Reset();
            foreach (var kv in LevelSpace.Levels)
                if (kv.Value != null && StaticIds.IsIndexed(kv.Key)) MoverPhase.OnLevelIndexed(kv.Key, kv.Value);
        }
        public override void OnSessionEnded(string reason) => MoverPhase.Reset();
    }
}
