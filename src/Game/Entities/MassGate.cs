using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    internal enum MassCmd : byte { SetSpeed, SetSpeedMult, SetActive, SetRubberband, SetVisual, SetIncrease, AdjustSpeed, Raise, SetHeight, MoveToHeight, ResetAffectors, SetObjectActive }

    /// <summary>
    /// World-script control of the death mass in a session (UT_GooController / DEN_DeathFloor setters called from
    /// level UnityEvents, goo speed zones, takeovers). See docs/analysis/07-death-mass-lifecycle.md for the vanilla rules.
    /// <para>Every call is classified by WHERE it comes from:</para>
    /// <list type="bullet">
    /// <item><b>Location calls</b> run inside a chain fired by one player's position (UT_TriggerZone / UT_PlayerTriggerRadius,
    /// UT_ChamberLoader enter/leave, M_Level.OnEnter): breakroom slow zones, secret-room freezes, region-start "room
    /// enter" triggers. They belong to the issuing peer (a client forwards them as <see cref="MassCommandMsg"/>; a host
    /// trigger fired by a remote player's proxy is ignored, its owner reports it). They drive the mass only while the
    /// issuer is the chased (lowest living) player; their stateful part (active, speed multiplier, rubber band, object
    /// active) is recorded per peer and used whenever that peer is chased.</item>
    /// <item><b>Session calls</b> run on the host outside any player-location chain: replicated button / lever chains
    /// (e.g. the Silos→Pipeworks pressure seal that stops the mass), M_Level load states, UT_GooTrigger outputs (mass
    /// height), vending raises, timers, animation events, gated door zones. They are progression events and apply to
    /// the whole session at once, whoever is chased. Clients forward their own copies as location calls of their player
    /// (same values, harmless) so chains that only ever run on a client (client-started timers) still reach the host.</item>
    /// </list>
    /// <para>Effective state (host, enforced every frame): for active / speed multiplier / rubber band / object active
    /// the most recent write among the session writes and the chased player's location writes wins (vanilla is "last
    /// call wins" too); fields nobody wrote keep the DEN_DeathFloor defaults. Previously switching the chased player
    /// re-applied that player's recorded values or the defaults, which undid the session-wide stop at the Silos hatch
    /// as soon as the lowest player changed.</para>
    /// <para>SetGooObjectActive / DestroyMass never disable or destroy the mass object (that killed replication and
    /// every client's kill check): they set the "object active" slot, which stops the mass (active=false) and hides its
    /// visual root on every machine (replicated by <see cref="MassNet"/>).</para>
    /// </summary>
    public static class MassGate
    {
        private struct Slot { public bool Set; public long Seq; public float Value; }
        private sealed class State { public Slot Active, SpeedMult, Rubber, Object; }

        private static readonly State _global = new State();
        private static readonly Dictionary<byte, State> _loc = new Dictionary<byte, State>();
        private static long _seq;
        private static readonly MethodInfo MoveSeq = AccessTools.Method(typeof(DEN_DeathFloor), "MoveToHeightSequence");
        internal static readonly AccessTools.FieldRef<DEN_DeathFloor, bool> Recentering = AccessTools.FieldRefAccess<DEN_DeathFloor, bool>("isRecentering");

        public static int AppliedSession, AppliedLocal, Recorded, Ignored, ProxyIgnored, ClientDropped;
        internal static int GooTriggerDepth;
        [ThreadStatic] internal static bool InZone;
        [ThreadStatic] private static bool _applying;

        /// <summary>Effective "object active" (false = SetGooObjectActive(false) / DestroyMass): hidden + stopped.</summary>
        public static bool ObjectActive { get; private set; } = true;
        /// <summary>Last effective values (host), for logging changes.</summary>
        private static bool _effActive = true, _effRubber = true, _effObject = true;
        private static float _effSpeedMult = 1f;
        private static bool _haveEff;

        // ------------------------------------------------------------ location scope

        private static readonly byte[] _scope = new byte[16];
        private static int _scopeDepth;

        /// <summary>A player-location chain (trigger zone, chamber, level enter) of <paramref name="peer"/> starts.
        /// Returns false (and enters nothing) for InvalidPeer; pair every true with <see cref="ExitLocation"/>.</summary>
        public static bool EnterLocation(byte peer)
        {
            if (!Net.Active || peer == NetConst.InvalidPeer) return false;
            if (_scopeDepth < _scope.Length) _scope[_scopeDepth] = peer;
            _scopeDepth++;
            return true;
        }

        public static void ExitLocation() { if (_scopeDepth > 0) _scopeDepth--; }

        /// <summary>Inside a player-location chain; <see cref="LocationPeer"/> is the player it belongs to.</summary>
        public static bool InLocation => _scopeDepth > 0;
        public static byte LocationPeer => _scopeDepth > 0 ? _scope[Math.Min(_scopeDepth, _scope.Length) - 1] : NetConst.InvalidPeer;

        /// <summary>Player a trigger collider belongs to: the local player, a remote player's proxy, or InvalidPeer.</summary>
        public static byte PeerOf(Collider other)
        {
            if (other == null) return NetConst.InvalidPeer;
            if (other.GetComponentInParent<ENT_Player>() != null) return Net.LocalPeer;
            var proxy = other.GetComponentInParent<ClimbTogether.Game.Players.RemotePlayerProxy>();
            return proxy != null ? proxy.OwnerPeer : NetConst.InvalidPeer;
        }

        // ------------------------------------------------------------ lifecycle

        internal static void Clear()
        {
            _loc.Clear(); _global.Active = _global.SpeedMult = _global.Rubber = _global.Object = default;
            _seq = 0; _haveEff = false; ObjectActive = true;
            AppliedSession = AppliedLocal = Recorded = Ignored = ProxyIgnored = ClientDropped = 0;
        }

        internal static void ForgetPeer(byte peer) => _loc.Remove(peer);

        /// <summary>Kept for MassControl: nothing to capture any more (defaults are the DEN_DeathFloor field initialisers).</summary>
        internal static void CaptureBaseline(DEN_DeathFloor f) { }

        // ------------------------------------------------------------ entry points

        /// <summary>Patch helper for a world-script call into the mass. True = run vanilla.</summary>
        internal static bool Local(MassCmd cmd, float v)
        {
            if (!Net.Active || _applying) return true;
            bool objectCmd = cmd == MassCmd.SetObjectActive;
            if (Net.IsClient)
            {
                // host values and host-fired chains replayed here: the client copy is overwritten by replication,
                // except object toggles, which must never disable the client's mass object
                if (Net.Suppressed) return !objectCmd;
                if (InLocation ? LocationPeer != Net.LocalPeer
                               : ClimbTogether.Game.Interact.InteractScope.Mirroring || GooTriggerDepth > 0)
                {
                    // a teammate's proxy fired a trigger here (that player reports it), or the host runs this chain
                    // itself (mirrored button / lever chain, UT_GooTrigger evaluated on the host's real mass)
                    ClientDropped++;
                    return false;
                }
                Net.Send(new MassCommandMsg { Cmd = (byte)cmd, Value = v }, Target.Host, Delivery.Reliable);
                return false;   // the host's replicated state is authoritative; never change the local copy
            }
            if (InLocation)
            {
                if (LocationPeer != Net.LocalPeer)
                {
                    // a remote player's proxy fired a trigger on the host: that player's own machine reports it
                    ProxyIgnored++;
                    CtLog.Debug($"[Entities] mass {cmd}({v:0.##}) from a proxy trigger of #{LocationPeer} ignored (owner reports it)");
                    return false;
                }
                Issue(Net.LocalPeer, cmd, v, false);
                return false;
            }
            Issue(Net.LocalPeer, cmd, v, true);
            return false;
        }

        internal static void OnCommand(MassCommandMsg m, MessageContext ctx)
        {
            if (!Net.IsHost || ctx.IsLocal) return;
            Issue(ctx.Sender, (MassCmd)m.Cmd, m.Value, false);
        }

        private static bool Stateful(MassCmd c) => c == MassCmd.SetActive || c == MassCmd.SetSpeedMult || c == MassCmd.SetRubberband || c == MassCmd.SetObjectActive;

        /// <summary>Host: a world script called a mass setter. <paramref name="session"/> = progression (applies to everybody).</summary>
        internal static void Issue(byte peer, MassCmd cmd, float v, bool session)
        {
            var f = DEN_DeathFloor.instance;
            if (f == null || float.IsNaN(v) || float.IsInfinity(v) || cmd > MassCmd.SetObjectActive || cmd == MassCmd.SetVisual) return;
            if (!session)
            {
                var issuer = PlayerRegistry.Get(peer);
                if (issuer != null && !issuer.Alive)
                {
                    Ignored++;
                    CtLog.Debug($"[Entities] mass {cmd}({v:0.##}) from #{peer} ignored: issuer is not alive");
                    return;
                }
            }
            var chased = MassControl.ChaseTarget();
            if (Stateful(cmd))
            {
                Write(session ? _global : Loc(peer), cmd, v);
                if (session || chased == null || chased.Peer == peer)
                {
                    if (session) AppliedSession++; else AppliedLocal++;
                    Enforce(f, chased, $"{cmd}({v:0.##}) {(session ? "session" : "from #" + peer)}");
                }
                else
                {
                    Recorded++;
                    CtLog.Info($"[Entities] mass {cmd}({v:0.##}) from #{peer} recorded: mass chases {chased}");
                }
                return;
            }
            if (!session && chased != null && chased.Peer != peer)
            {
                Ignored++;
                CtLog.Info($"[Entities] mass {cmd}({v:0.##}) from #{peer} ignored: mass chases {chased}");
                return;
            }
            Apply(f, cmd, v);
            if (session) AppliedSession++; else AppliedLocal++;
            CtLog.Info($"[Entities] mass {cmd}({v:0.##}) {(session ? "session-wide" : "from #" + peer)} applied (chased {(chased != null ? chased.ToString() : "-")})");
        }

        private static State Loc(byte peer)
        {
            if (!_loc.TryGetValue(peer, out var s)) _loc[peer] = s = new State();
            return s;
        }

        private static void Write(State s, MassCmd cmd, float v)
        {
            var slot = new Slot { Set = true, Seq = ++_seq, Value = v };
            switch (cmd)
            {
                case MassCmd.SetActive: s.Active = slot; break;
                case MassCmd.SetSpeedMult: slot.Value = Mathf.Clamp(v, 0f, 100f); s.SpeedMult = slot; break;
                case MassCmd.SetRubberband: s.Rubber = slot; break;
                case MassCmd.SetObjectActive: s.Object = slot; break;
            }
        }

        private static float Pick(Slot g, Slot l, float def)
        {
            if (l.Set && (!g.Set || l.Seq > g.Seq)) return l.Value;
            return g.Set ? g.Value : def;
        }

        /// <summary>Host: make the floor's flags match session writes + the chased player's location writes.</summary>
        internal static void Enforce(DEN_DeathFloor f, NetPlayer chased, string why)
        {
            if (f == null) return;
            State l = chased != null && _loc.TryGetValue(chased.Peer, out var s) ? s : null;
            var empty = default(Slot);
            bool active = Pick(_global.Active, l?.Active ?? empty, 1f) > 0.5f;
            float smult = Pick(_global.SpeedMult, l?.SpeedMult ?? empty, 1f);
            bool rubber = Pick(_global.Rubber, l?.Rubber ?? empty, 1f) > 0.5f;
            bool obj = Pick(_global.Object, l?.Object ?? empty, 1f) > 0.5f;
            ObjectActive = obj;
            bool flag = active && obj;
            _applying = true;
            try
            {
                // never fight OffsetEntity's 1 s "WaitToHarm" (it restores its own copy of the flag afterwards)
                if (MassNet.Active(f) != flag && !Recentering(f)) f.SetActive(flag);
                if (!Mathf.Approximately(MassNet.SpeedMult(f), smult)) f.SetSpeedMultiplier(smult);
                if (MassNet.Rubberband(f) != rubber) f.SetRubberbandActive(rubber);
            }
            finally { _applying = false; }
            MassNet.ApplyObjectVisual(f, obj);
            if (!_haveEff || active != _effActive || obj != _effObject || rubber != _effRubber || !Mathf.Approximately(smult, _effSpeedMult))
            {
                if (why != null || _haveEff)
                    CtLog.Info($"[Entities] mass state for {(chased != null ? chased.ToString() : "nobody")}: active={active} object={obj} speedMult={smult:0.##} rubberband={rubber}" +
                               (why != null ? $" after {why}" : " (chased player changed)"));
                _haveEff = true; _effActive = active; _effObject = obj; _effRubber = rubber; _effSpeedMult = smult;
            }
        }

        private static void Apply(DEN_DeathFloor f, MassCmd cmd, float v)
        {
            _applying = true;
            try
            {
                switch (cmd)
                {
                    case MassCmd.SetSpeed: f.SetSpeed(Mathf.Clamp(v, 0f, 1000f)); break;
                    case MassCmd.SetIncrease: f.SetSpeedIncreaseMultiplier(Mathf.Clamp(v, 0f, 100f)); break;
                    case MassCmd.AdjustSpeed: f.AdjustSpeed(Mathf.Clamp(v, -100f, 100f)); break;
                    case MassCmd.Raise: f.RaiseOverTime(Mathf.Clamp(v, -1000f, 1000f)); break;
                    case MassCmd.SetHeight: f.SetHeight(v + LevelSpace.WorldOffset().y); break;
                    case MassCmd.MoveToHeight:
                        if (MoveSeq?.Invoke(f, new object[] { v + LevelSpace.WorldOffset().y }) is IEnumerator it) f.StartCoroutine(it);
                        break;
                    case MassCmd.ResetAffectors: f.StopAllCoroutines(); break;
                }
            }
            finally { _applying = false; }
        }

        /// <summary>Host, every frame (MassControl.HostUpdate).</summary>
        internal static void OnChasedChanged(NetPlayer chased) => Enforce(DEN_DeathFloor.instance, chased, null);

        public static string Describe() => $"gate session {AppliedSession} local {AppliedLocal} recorded {Recorded} ignored {Ignored} proxyIgnored {ProxyIgnored} clientDropped {ClientDropped} peers {_loc.Count} {MassScopes.Describe()}";

        public static string DescribeState()
        {
            var f = DEN_DeathFloor.instance;
            if (f == null) return "no mass";
            var sb = new System.Text.StringBuilder();
            sb.Append($"y {f.transform.position.y:0.0} active {MassNet.Active(f)} object {ObjectActive} canKill {MassNet.CanKill(f)} started {MassNet.HasStarted(f)} speed {f.speed:0.###} speedMult {MassNet.SpeedMult(f):0.##} rubber {MassNet.Rubberband(f)}");
            sb.Append(" | session ").Append(Fmt(_global));
            foreach (var kv in _loc) sb.Append(" | #").Append(kv.Key).Append(' ').Append(Fmt(kv.Value));
            var chased = MassControl.ChaseTarget();
            sb.Append(" | chases ").Append(chased != null ? chased.ToString() : "-").Append(" | ").Append(Describe());
            return sb.ToString();
        }

        private static string Fmt(State s)
        {
            string F(string n, Slot x) => x.Set ? $"{n}={x.Value:0.##}@{x.Seq} " : "";
            return "{" + F("active", s.Active) + F("speedMult", s.SpeedMult) + F("rubber", s.Rubber) + F("object", s.Object) + "}";
        }
    }

    /// <summary>World-script entry points into the mass (all mass-specific; vanilla when !Net.Active).</summary>
    [HarmonyPatch]
    internal static class MassGatePatches
    {
        private static float OffsetFree(float worldY) => worldY - LevelSpace.WorldOffset().y;

        [HarmonyPatch(typeof(DEN_DeathFloor), nameof(DEN_DeathFloor.SetSpeed), new[] { typeof(float) })]
        [HarmonyPrefix] private static bool SetSpeedP(float __0) => MassGate.Local(MassCmd.SetSpeed, __0);
        [HarmonyPatch(typeof(DEN_DeathFloor), nameof(DEN_DeathFloor.SetSpeedMultiplier))]
        [HarmonyPrefix] private static bool SetSpeedMultP(float __0) => MassGate.Local(MassCmd.SetSpeedMult, __0);
        [HarmonyPatch(typeof(DEN_DeathFloor), nameof(DEN_DeathFloor.SetActive))]
        [HarmonyPrefix] private static bool SetActiveP(bool __0) => MassGate.Local(MassCmd.SetActive, __0 ? 1f : 0f);
        [HarmonyPatch(typeof(DEN_DeathFloor), nameof(DEN_DeathFloor.SetRubberbandActive))]
        [HarmonyPrefix] private static bool SetRubberP(bool __0) => MassGate.Local(MassCmd.SetRubberband, __0 ? 1f : 0f);
        [HarmonyPatch(typeof(DEN_DeathFloor), nameof(DEN_DeathFloor.SetSpeedIncreaseMultiplier))]
        [HarmonyPrefix] private static bool SetIncP(float __0) => MassGate.Local(MassCmd.SetIncrease, __0);
        [HarmonyPatch(typeof(DEN_DeathFloor), nameof(DEN_DeathFloor.AdjustSpeed))]
        [HarmonyPrefix] private static bool AdjustP(float __0) => MassGate.Local(MassCmd.AdjustSpeed, __0);
        [HarmonyPatch(typeof(DEN_DeathFloor), nameof(DEN_DeathFloor.RaiseOverTime))]
        [HarmonyPrefix] private static bool RaiseP(float __0) => MassGate.Local(MassCmd.Raise, __0);
        [HarmonyPatch(typeof(DEN_DeathFloor), nameof(DEN_DeathFloor.SetHeight), new[] { typeof(float) })]
        [HarmonyPrefix] private static bool SetHeightP(float __0) => MassGate.Local(MassCmd.SetHeight, OffsetFree(__0));

        [HarmonyPatch(typeof(DEN_DeathFloor), nameof(DEN_DeathFloor.MoveToHeightOfTransform))]
        [HarmonyPrefix]
        private static bool MoveToP(Transform __0) => __0 == null || MassGate.Local(MassCmd.MoveToHeight, OffsetFree(__0.position.y));

        [HarmonyPatch(typeof(DEN_DeathFloor), nameof(DEN_DeathFloor.SetHeightRelativeToTransform))]
        [HarmonyPrefix]
        private static bool SetRelP(float __0, Transform __1) => __1 == null || MassGate.Local(MassCmd.SetHeight, OffsetFree(__1.position.y + __0));

        // ---- UT_GooController calls that bypass the DEN_DeathFloor setters ----

        [HarmonyPatch(typeof(UT_GooController), nameof(UT_GooController.SetGooObjectActive))]
        [HarmonyPrefix]
        private static bool GooObjectP(bool __0) => MassGate.Local(MassCmd.SetObjectActive, __0 ? 1f : 0f);

        [HarmonyPatch(typeof(UT_GooController), nameof(UT_GooController.DestroyMass))]
        [HarmonyPrefix]
        private static bool DestroyP() => MassGate.Local(MassCmd.SetObjectActive, 0f);

        [HarmonyPatch(typeof(UT_GooController), nameof(UT_GooController.ResetAffectors))]
        [HarmonyPrefix]
        private static bool ResetP() => MassGate.Local(MassCmd.ResetAffectors, 0f);

        // ---- player-location chains that are not trigger zones (zones: Interact/DoorPatches) ----

        [HarmonyPatch(typeof(UT_ChamberLoader), nameof(UT_ChamberLoader.EnterChamber))]
        [HarmonyPrefix] private static void ChamberEnterP(out bool __state) => __state = MassGate.EnterLocation(Net.LocalPeer);
        [HarmonyPatch(typeof(UT_ChamberLoader), nameof(UT_ChamberLoader.EnterChamber))]
        [HarmonyFinalizer] private static Exception ChamberEnterF(bool __state, Exception __exception) { if (__state) MassGate.ExitLocation(); return __exception; }
        [HarmonyPatch(typeof(UT_ChamberLoader), nameof(UT_ChamberLoader.LeaveChamber))]
        [HarmonyPrefix] private static void ChamberLeaveP(out bool __state) => __state = MassGate.EnterLocation(Net.LocalPeer);
        [HarmonyPatch(typeof(UT_ChamberLoader), nameof(UT_ChamberLoader.LeaveChamber))]
        [HarmonyFinalizer] private static Exception ChamberLeaveF(bool __state, Exception __exception) { if (__state) MassGate.ExitLocation(); return __exception; }

        // ---- UT_GooTrigger: fires on the mass height; clients see only the replicated height, the host runs it ----

        [HarmonyPatch(typeof(UT_GooTrigger), nameof(UT_GooTrigger.Check))]
        [HarmonyPrefix] private static void GooTriggerP() { if (Net.Active) MassGate.GooTriggerDepth++; }
        [HarmonyPatch(typeof(UT_GooTrigger), nameof(UT_GooTrigger.Check))]
        [HarmonyFinalizer] private static Exception GooTriggerF(Exception __exception) { if (MassGate.GooTriggerDepth > 0) MassGate.GooTriggerDepth--; return __exception; }

        // ---- goo speed zones: location-based, so they only count for the chased player ----

        [HarmonyPatch(typeof(UT_GooSpeedZone), "Update")]
        [HarmonyPrefix]
        private static void ZonePrefix() { MassGate.InZone = Net.Active; }

        [HarmonyPatch(typeof(UT_GooSpeedZone), "Update")]
        [HarmonyFinalizer]
        private static void ZoneFinalizer() { MassGate.InZone = false; }

        [HarmonyPatch(typeof(DEN_DeathFloor), nameof(DEN_DeathFloor.SetUpdateSpeedMultiplier))]
        [HarmonyPrefix]
        private static bool FrameMultPrefix(DEN_DeathFloor __instance, float __0)
        {
            if (!Net.Active) return true;
            if (MassGate.InZone)
            {
                if (Net.IsClient) { if (__instance.gameObject.activeInHierarchy) MassControl.CaptureClientZoneMult(__0); return true; }
                var chased = MassControl.ChaseTarget();
                return chased == null || chased.IsLocal; // host's own zone: only while the host is the chased player
            }
            if (Net.IsClient && __instance.gameObject.activeInHierarchy) MassControl.CaptureClientFrameMult(__0);
            return true;
        }

        // ---- takeovers (mass pinned to a scripted transform) ----

        [HarmonyPatch(typeof(UT_GooTakeover), "Update")]
        [HarmonyPrefix]
        private static bool TakeoverPrefix(UT_GooTakeover __instance)
        {
            if (!Net.Active || __instance == null || !__instance.active) return true;
            if (Net.IsClient) return false; // height is replicated
            var chased = MassControl.ChaseTarget();
            if (chased == null || chased.IsLocal) return true;
            ushort lvl = LevelSpace.LevelOf(__instance.transform);
            return lvl != LevelSpace.NoLevel && lvl == chased.Level;
        }
    }
}
