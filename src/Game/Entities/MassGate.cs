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

        public static bool ObjectActive { get; private set; } = true;
        private static bool _effActive = true, _effRubber = true, _effObject = true;
        private static float _effSpeedMult = 1f;
        private static bool _haveEff;


        private static readonly byte[] _scope = new byte[16];
        private static int _scopeDepth;

        public static bool EnterLocation(byte peer)
        {
            if (!Net.Active || peer == NetConst.InvalidPeer) return false;
            if (_scopeDepth < _scope.Length) _scope[_scopeDepth] = peer;
            _scopeDepth++;
            return true;
        }

        public static void ExitLocation() { if (_scopeDepth > 0) _scopeDepth--; }

        public static bool InLocation => _scopeDepth > 0;
        public static byte LocationPeer => _scopeDepth > 0 ? _scope[Math.Min(_scopeDepth, _scope.Length) - 1] : NetConst.InvalidPeer;

        public static byte PeerOf(Collider other)
        {
            if (other == null) return NetConst.InvalidPeer;
            if (other.GetComponentInParent<ENT_Player>() != null) return Net.LocalPeer;
            var proxy = other.GetComponentInParent<ClimbTogether.Game.Players.RemotePlayerProxy>();
            return proxy != null ? proxy.OwnerPeer : NetConst.InvalidPeer;
        }


        internal static void Clear()
        {
            _loc.Clear(); _global.Active = _global.SpeedMult = _global.Rubber = _global.Object = default;
            _seq = 0; _haveEff = false; ObjectActive = true;
            AppliedSession = AppliedLocal = Recorded = Ignored = ProxyIgnored = ClientDropped = 0;
        }

        internal static void ForgetPeer(byte peer) => _loc.Remove(peer);

        internal static bool Inherit(byte to, byte from)
        {
            if (to == from || !_loc.TryGetValue(from, out var src)) return false;
            _loc[to] = new State { Active = src.Active, SpeedMult = src.SpeedMult, Rubber = src.Rubber, Object = src.Object };
            return true;
        }

        internal static void CaptureBaseline(DEN_DeathFloor f) { }


        internal static bool Local(MassCmd cmd, float v)
        {
            if (!Net.Active || _applying) return true;
            bool objectCmd = cmd == MassCmd.SetObjectActive;
            if (Net.IsClient)
            {
                if (Net.Suppressed) return !objectCmd;
                if (InLocation ? LocationPeer != Net.LocalPeer
                               : ClimbTogether.Game.Interact.InteractScope.Mirroring || GooTriggerDepth > 0)
                {
                    ClientDropped++;
                    return false;
                }
                Net.Send(new MassCommandMsg { Cmd = (byte)cmd, Value = v }, Target.Host, Delivery.Reliable);
                return false;
            }
            if (InLocation && !ClimbTogether.Game.Interact.Doors.InGatedChain)
            {
                if (LocationPeer != Net.LocalPeer)
                {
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

        internal static void ResolveFor(byte peer, out bool active, out bool obj, out float speedMult)
        {
            State l = _loc.TryGetValue(peer, out var s) ? s : null;
            var empty = default(Slot);
            active = Pick(_global.Active, l?.Active ?? empty, 1f) > 0.5f;
            obj = Pick(_global.Object, l?.Object ?? empty, 1f) > 0.5f;
            speedMult = Pick(_global.SpeedMult, l?.SpeedMult ?? empty, 1f);
        }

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
                    case MassCmd.SetHeight: f.SetHeight(BelowPlayers(cmd, v + LevelSpace.WorldOffset().y)); break;
                    case MassCmd.MoveToHeight:
                        if (MoveSeq?.Invoke(f, new object[] { BelowPlayers(cmd, v + LevelSpace.WorldOffset().y) }) is IEnumerator it) f.StartCoroutine(it);
                        break;
                    case MassCmd.ResetAffectors: f.StopAllCoroutines(); break;
                }
            }
            finally { _applying = false; }
        }

        public const float PlayerClearance = 3f;
        public static int HeightClamps;

        private static float BelowPlayers(MassCmd cmd, float worldY)
        {
            var lowest = MassRun.LowestPresent();
            if (lowest == null) return worldY;
            float cap = lowest.Position.y - PlayerClearance;
            if (worldY <= cap) return worldY;
            HeightClamps++;
            CtLog.Info($"[Entities] mass {cmd} to y {worldY:0.0} would swallow {lowest} (y {lowest.Position.y:0.0}): lowered to {cap:0.0}");
            return cap;
        }

        internal static void OnChasedChanged(NetPlayer chased) => Enforce(DEN_DeathFloor.instance, chased, null);

        public static string Describe() => $"gate session {AppliedSession} local {AppliedLocal} recorded {Recorded} ignored {Ignored} proxyIgnored {ProxyIgnored} clientDropped {ClientDropped} heightClamps {HeightClamps} peers {_loc.Count} {MassScopes.Describe()}";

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


        [HarmonyPatch(typeof(UT_GooController), nameof(UT_GooController.SetGooObjectActive))]
        [HarmonyPrefix]
        private static bool GooObjectP(bool __0) => MassGate.Local(MassCmd.SetObjectActive, __0 ? 1f : 0f);

        [HarmonyPatch(typeof(UT_GooController), nameof(UT_GooController.DestroyMass))]
        [HarmonyPrefix]
        private static bool DestroyP() => MassGate.Local(MassCmd.SetObjectActive, 0f);

        [HarmonyPatch(typeof(UT_GooController), nameof(UT_GooController.ResetAffectors))]
        [HarmonyPrefix]
        private static bool ResetP() => MassGate.Local(MassCmd.ResetAffectors, 0f);


        [HarmonyPatch(typeof(UT_ChamberLoader), nameof(UT_ChamberLoader.EnterChamber))]
        [HarmonyPrefix] private static void ChamberEnterP(out bool __state) => __state = MassGate.EnterLocation(Net.LocalPeer);
        [HarmonyPatch(typeof(UT_ChamberLoader), nameof(UT_ChamberLoader.EnterChamber))]
        [HarmonyFinalizer] private static Exception ChamberEnterF(bool __state, Exception __exception) { if (__state) MassGate.ExitLocation(); return __exception; }
        [HarmonyPatch(typeof(UT_ChamberLoader), nameof(UT_ChamberLoader.LeaveChamber))]
        [HarmonyPrefix] private static void ChamberLeaveP(out bool __state) => __state = MassGate.EnterLocation(Net.LocalPeer);
        [HarmonyPatch(typeof(UT_ChamberLoader), nameof(UT_ChamberLoader.LeaveChamber))]
        [HarmonyFinalizer] private static Exception ChamberLeaveF(bool __state, Exception __exception) { if (__state) MassGate.ExitLocation(); return __exception; }


        [HarmonyPatch(typeof(UT_GooTrigger), nameof(UT_GooTrigger.Check))]
        [HarmonyPrefix] private static void GooTriggerP() { if (Net.Active) MassGate.GooTriggerDepth++; }
        [HarmonyPatch(typeof(UT_GooTrigger), nameof(UT_GooTrigger.Check))]
        [HarmonyFinalizer] private static Exception GooTriggerF(Exception __exception) { if (MassGate.GooTriggerDepth > 0) MassGate.GooTriggerDepth--; return __exception; }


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
                return chased == null || chased.IsLocal;
            }
            if (Net.IsClient && __instance.gameObject.activeInHierarchy) MassControl.CaptureClientFrameMult(__0);
            return true;
        }


        [HarmonyPatch(typeof(UT_GooTakeover), "Update")]
        [HarmonyPrefix]
        private static bool TakeoverPrefix(UT_GooTakeover __instance)
        {
            if (!Net.Active || __instance == null || !__instance.active) return true;
            if (Net.IsClient) return false;
            var chased = MassControl.ChaseTarget();
            if (chased == null || chased.IsLocal) return true;
            ushort lvl = LevelSpace.LevelOf(__instance.transform);
            return lvl != LevelSpace.NoLevel && lvl == chased.Level;
        }
    }
}
