using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    /// <summary>
    /// Chase rule of the death mass per region: in the Abyss it chases the NEAREST living player, everywhere else the
    /// lowest (<see cref="MassControl.ChaseTarget"/>).
    ///
    /// In vanilla the Abyss "mass" is mainly a different entity: the Face (<c>DEN_Face</c>, "Mass Reformation" in
    /// Campaign_Interlude_Habitation_To_Abyss_01 / M4_Abyss_Endless_Intro_01; placed in M4_Abyss_Intro_01, spawned by
    /// "Trigger - Spawn Face"; GM_Endless_Abyss has no DEN_DeathFloor at all). It is a 3D steering chaser that binds its
    /// target once in Start; <see cref="FaceChase"/> keeps it on the nearest living player. The campaign death floor
    /// still runs in parts of the Abyss (Goo_Starter in the Handle levels) and uses the rule below.
    ///
    /// "In the Abyss": the vanilla-rule target (the lowest trusted living player, i.e. where the mass is) stands in a
    /// level whose <c>M_Level.region.regionName</c> is "abyss". Every Abyss region asset has that name:
    /// Region_Abyss_Campaign (campaign; its transition levels M3_Habitation_Lab_Ending,
    /// Campaign_Interlude_Habitation_To_Abyss_01, Campaign_Interlude_Duct_To_Abyss_01 / M4_Abyss_Endless_Intro_01 are
    /// generated in it), Region_Abyss_Endless, Region_Abyss_Endless_Start (Endless Abyss) and Region_Abyss_Breakroom.
    ///
    /// "Nearest" uses the mass's own reference: DEN_DeathFloor is a horizontal plane that only moves in y (its x/z snap
    /// to the chased player) and measures <c>playerDistance = |mass.y − player.y|</c>, so the distance is that height
    /// difference. Hysteresis: the target only changes when another player is nearer by more than
    /// <see cref="SwitchMargin"/> (and at least <see cref="MinHoldSeconds"/> after the last change), so two players at
    /// similar distances do not flip it every frame. The chosen player is returned by ChaseTarget, so the rubber band,
    /// the 300 m boost, the clamps, the level multiplier and MassGate all use it.
    /// The host announces the target (<see cref="MassChaseMsg"/>) so clients show the same one.
    /// </summary>
    public static class MassAbyss
    {
        public const float SwitchMargin = 3f;
        public const float MinHoldSeconds = 1.5f;

        /// <summary>True while the nearest-player rule is in force (host: computed; client: as announced).</summary>
        public static bool InAbyss { get; private set; }
        public static int Switches { get; private set; }
        private static float _lastSwitch = -100f;

        // client: the host's announcement
        private static byte _hostPeer = NetConst.InvalidPeer;
        private static bool _hostAbyss;
        private static float _nextResend;
        private static byte _sentPeer = NetConst.InvalidPeer;
        private static bool _sentAbyss;

        public static bool IsAbyss(M_Level l)
        {
            if (l == null) return false;
            if (l.region != null)
                return string.Equals(l.region.regionName, "abyss", StringComparison.OrdinalIgnoreCase) ||
                       l.region.name.IndexOf("Region_Abyss", StringComparison.OrdinalIgnoreCase) >= 0;
            // levels spawned without a region (level tester playlists): by prefab name, M4_Abyss_* only
            return l.name.StartsWith("M4_Abyss", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Distance from the mass's reference point (its surface height) to a player.</summary>
        public static float Distance(float massY, NetPlayer p) => Mathf.Abs(p.Position.y - massY);

        /// <summary>
        /// Host: picks the chased player. <paramref name="lowest"/> = the lowest trusted living player (vanilla rule);
        /// <paramref name="current"/> = the previous target (null if none / no longer trusted).
        /// </summary>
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

        /// <summary>Client: the host's announced target, if it is a living registered player.</summary>
        internal static NetPlayer HostTarget()
        {
            if (!Net.IsClient || _hostPeer == NetConst.InvalidPeer) return null;
            var p = PlayerRegistry.Get(_hostPeer);
            return p != null && p.Alive ? p : null;
        }

        /// <summary>Host Update (after ChaseTarget): announce changes at once, and every 2 s for joiners / losses.</summary>
        internal static void HostAnnounce(NetPlayer chased)
        {
            if (!Net.IsHost) return;
            byte peer = chased != null ? chased.Peer : NetConst.InvalidPeer;
            float now = Time.unscaledTime;
            if (peer == _sentPeer && InAbyss == _sentAbyss && now < _nextResend) return;
            bool changed = peer != _sentPeer || InAbyss != _sentAbyss;
            _sentPeer = peer; _sentAbyss = InAbyss; _nextResend = now + 2f;
            Net.Send(new MassChaseMsg { Peer = peer, Abyss = InAbyss }, Target.Others, changed ? Delivery.Reliable : Delivery.Unreliable);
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
        }

        internal static void Clear()
        {
            FaceChase.Clear();
            InAbyss = false; Switches = 0; _lastSwitch = -100f;
            _hostPeer = NetConst.InvalidPeer; _hostAbyss = false;
            _sentPeer = NetConst.InvalidPeer; _sentAbyss = false; _nextResend = 0f;
        }

        public static string Describe() => $"{(InAbyss ? "abyss: nearest" : "lowest")} switches {Switches} faceSwitches {FaceChase.Switches}";
    }

    /// <summary>
    /// The Abyss Face (DEN_Face) chases the nearest living player. Vanilla binds <c>target</c> once in Start (the
    /// session rewrite makes that the nearest player at spawn) and never changes it, so it kept chasing a teammate who
    /// died or fell far behind. Distance = the Face's own measure: 3D from its head to the target's position
    /// (<c>headDistance</c>). Hysteresis: switch only when another player is nearer by max(5 m, 15 %) and the current
    /// target was held for 2 s; a dead / untrusted target is replaced at once. Everything in the Face (head distance,
    /// rubber band, the &gt;50 / &gt;100 m boosts, kill check, stalk / hunt / block / dive positions, mass buffs via the AI
    /// player rewrite) reads <c>target</c>, so it stays consistent; the target peer is replicated by EntityNet, so clients
    /// show the same one.
    /// </summary>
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
            var all = PlayerRegistry.All;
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

    /// <summary>Host → others: the player the death mass chases and whether the Abyss (nearest-player) rule applies.</summary>
    [NetMessage(MsgIds.EntitiesBase + 41, RateLimit = 20)]
    public struct MassChaseMsg : INetMessage
    {
        public byte Peer;
        public bool Abyss;
        public void Write(BitWriter w) { w.WriteByte(Peer); w.WriteBool(Abyss); }
        public void Read(BitReader r) { Peer = r.ReadByte(); Abyss = r.ReadBool(); }
    }
}
