using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    public static class MassAbyss
    {
        public const float SwitchMargin = 3f;
        public const float MinHoldSeconds = 1.5f;

        public static bool InAbyss { get; private set; }
        public static int Switches { get; private set; }
        private static float _lastSwitch = -100f;

        private static byte _hostPeer = NetConst.InvalidPeer;
        private static bool _hostAbyss;
        private static float _nextResend;
        private static byte _sentPeer = NetConst.InvalidPeer;
        private static bool _sentAbyss;
        private static byte[] _sentSheltered = new byte[0];

        public static bool IsAbyss(M_Level l)
        {
            if (l == null) return false;
            if (l.region != null)
                return string.Equals(l.region.regionName, "abyss", StringComparison.OrdinalIgnoreCase) ||
                       l.region.name.IndexOf("Region_Abyss", StringComparison.OrdinalIgnoreCase) >= 0;
            return l.name.StartsWith("M4_Abyss", StringComparison.OrdinalIgnoreCase);
        }

        public static float Distance(float massY, NetPlayer p) => Mathf.Abs(p.Position.y - massY);

        internal static NetPlayer Pick(IReadOnlyList<NetPlayer> all, Func<NetPlayer, bool> trusted, NetPlayer lowest, NetPlayer current)
        {
            var f = DEN_DeathFloor.instance;
            InAbyss = lowest != null && f != null && IsAbyss(MassControl.LevelOf(lowest));
            if (!InAbyss) return null;
            float massY = f.transform.position.y;
            NetPlayer best = null; float bestD = float.PositiveInfinity;
            for (int i = 0; i < all.Count; i++)
            {
                var p = all[i];
                if (!trusted(p)) continue;
                float d = Distance(massY, p);
                if (d < bestD) { bestD = d; best = p; }
            }
            if (best == null) return null;
            if (current != null && current != best && trusted(current))
            {
                float curD = Distance(massY, current);
                if (bestD > curD - SwitchMargin || Time.time - _lastSwitch < MinHoldSeconds) return current;
            }
            if (current != best) { _lastSwitch = Time.time; Switches++; }
            return best;
        }

        internal static NetPlayer HostTarget()
        {
            if (!Net.IsClient || _hostPeer == NetConst.InvalidPeer) return null;
            var p = PlayerRegistry.Get(_hostPeer);
            return p != null && p.Alive ? p : null;
        }

        internal static void HostAnnounce(NetPlayer chased)
        {
            if (!Net.IsHost) return;
            byte peer = chased != null ? chased.Peer : NetConst.InvalidPeer;
            float now = Time.unscaledTime;
            var sheltered = System.Linq.Enumerable.ToArray(MassTeam.Plan.Sheltered);
            bool changed = peer != _sentPeer || InAbyss != _sentAbyss || !System.Linq.Enumerable.SequenceEqual(sheltered, _sentSheltered);
            if (!changed && now < _nextResend) return;
            _sentSheltered = sheltered;
            _sentPeer = peer; _sentAbyss = InAbyss; _nextResend = now + 2f;
            Net.Send(new MassChaseMsg { Peer = peer, Abyss = InAbyss, Sheltered = sheltered }, Target.Others, changed ? Delivery.Reliable : Delivery.Unreliable);
        }

        internal static void OnChaseMsg(MassChaseMsg m, MessageContext ctx)
        {
            if (!ctx.FromHost || ctx.IsLocal || !Net.IsClient) return;
            if (m.Peer != _hostPeer || m.Abyss != _hostAbyss)
            {
                var p = PlayerRegistry.Get(m.Peer);
                CtLog.Info($"[Entities] host: mass chases {(p != null ? p.ToString() : "#" + m.Peer)} ({(m.Abyss ? "abyss: nearest" : "lowest")})");
            }
            _hostPeer = m.Peer; _hostAbyss = m.Abyss;
            InAbyss = m.Abyss;
            MassTeam.TakeSheltered(m.Sheltered);
        }

        internal static void Clear()
        {
            FaceChase.Clear();
            InAbyss = false; Switches = 0; _lastSwitch = -100f;
            _hostPeer = NetConst.InvalidPeer; _hostAbyss = false;
            _sentPeer = NetConst.InvalidPeer; _sentAbyss = false; _nextResend = 0f; _sentSheltered = new byte[0];
        }

        public static string Describe() => $"{(InAbyss ? "abyss: nearest" : "lowest")} switches {Switches} faceSwitches {FaceChase.Switches}";
    }

    [HarmonyPatch(typeof(DEN_Face), nameof(DEN_Face.Update))]
    internal static class FaceChase
    {
        public const float MinMargin = 5f, Ratio = 0.85f, HoldSeconds = 2f;
        private static readonly Dictionary<DEN_Face, float> _since = new Dictionary<DEN_Face, float>();
        public static int Switches;

        private static void Prefix(DEN_Face __instance)
        {
            if (!Net.Active || __instance == null || __instance.dead || !__instance.active) return;
            var net = EntityNet.Of(__instance);
            if (net != null ? !net.HasAuthority : !Net.IsHost) return;
            try { Tick(__instance); } catch (Exception e) { CtLog.Debug("[Entities] face chase: " + e.Message); }
        }

        private static bool Usable(NetPlayer p) =>
            p != null && p.Alive && p.TargetObject != null && !MassRun.Away(p) &&
            (p.IsLocal || p.Level == LevelSpace.NoLevel || LevelSpace.TryGetLevel(p.Level, out _));

        private static void Tick(DEN_Face face)
        {
            Vector3 head = face.transform.position;
            var cur = AIPlayer.ForTransform(face.target);
            bool curOk = Usable(cur);
            NetPlayer best = null; float bestD = float.PositiveInfinity;
            var all = PlayerRegistry.InRun;
            for (int i = 0; i < all.Count; i++)
            {
                var p = all[i];
                if (!Usable(p)) continue;
                float d = Vector3.Distance(head, p.Position);
                if (d < bestD) { bestD = d; best = p; }
            }
            if (best == null || best == cur) return;
            float now = Time.time;
            if (curOk)
            {
                float curD = Vector3.Distance(head, cur.Position);
                if (bestD > Mathf.Min(curD - MinMargin, curD * Ratio)) return;
                if (_since.TryGetValue(face, out var t0) && now - t0 < HoldSeconds) return;
            }
            face.SetTarget(best.TargetObject.transform);
            _since[face] = now;
            Switches++;
            CtLog.Info($"[Entities] face '{face.name}' now chases {best} ({bestD:0.0} m from its head" +
                       (cur != null ? $"; was {cur}{(curOk ? $" at {Vector3.Distance(head, cur.Position):0.0} m" : " (dead / gone)")})" : ")"));
        }

        internal static void Clear() { _since.Clear(); Switches = 0; }
    }

    [NetMessage(MsgIds.EntitiesBase + 41, RateLimit = 20)]
    public struct MassChaseMsg : INetMessage
    {
        public byte Peer;
        public bool Abyss;
        public byte[] Sheltered;
        public void Write(BitWriter w) { w.WriteByte(Peer); w.WriteBool(Abyss); w.WriteBlob(Sheltered); }
        public void Read(BitReader r) { Peer = r.ReadByte(); Abyss = r.ReadBool(); Sheltered = r.ReadBlob(256); }
    }
}
