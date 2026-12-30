using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    public static class MassGate
    {
        private sealed class Scope
        {
            public byte Peer;
            public MassSource Source;
            public MassEventFlags Flags;
            public bool Chamber;
            public MassScopes.TimerOwner Timer;
            public readonly List<MassCall> Calls = new List<MassCall>();
        }

        internal struct ApplyScope : IDisposable
        {
            private readonly bool _before;
            internal ApplyScope(bool before) { _before = before; }
            public void Dispose() => _applying = _before;
        }

        internal static readonly AccessTools.FieldRef<DEN_DeathFloor, bool> Recentering = AccessTools.FieldRefAccess<DEN_DeathFloor, bool>("isRecentering");

        public static int Events, Sessions, ProxyIgnored, ClientDropped;
        internal static int GooTriggerDepth, TimerDepth;
        [ThreadStatic] internal static bool InZone;
        [ThreadStatic] private static bool _applying;

        private static readonly List<Scope> _scopes = new List<Scope>();
        private static int _depth;
        private static string _state;

        public static bool ObjectActive => Net.IsHost ? MassTeam.Plan.Object : true;

        internal static ApplyScope Applying()
        {
            var s = new ApplyScope(_applying);
            _applying = true;
            return s;
        }

        public static bool EnterLocation(byte peer) => EnterLocation(peer, null, MassEventFlags.None);

        internal static bool EnterLocation(byte peer, Component source, MassEventFlags flags, bool chamber = false)
        {
            var from = default(MassSource);
            if (source != null)
            {
                from.Level = LevelSpace.LevelOf(source.transform);
                if (StaticIds.TryGet(source.transform, out var id)) from.Id = id.Value;
            }
            return Enter(peer, from, flags, chamber, null);
        }

        internal static bool EnterTimer(MassScopes.TimerOwner owner) =>
            Enter(owner.Peer, owner.Source, owner.Flags & ~(MassEventFlags.Enter | MassEventFlags.Exit), false, owner);

        internal static bool ReenterLocation(byte peer, MassSource source, MassEventFlags flags) =>
            Enter(peer, source, flags & ~(MassEventFlags.Enter | MassEventFlags.Exit), false, null);

        private static bool Enter(byte peer, MassSource source, MassEventFlags flags, bool chamber, MassScopes.TimerOwner timer)
        {
            if (!Net.Active || peer == NetConst.InvalidPeer) return false;
            while (_scopes.Count <= _depth) _scopes.Add(new Scope());
            var s = _scopes[_depth++];
            s.Peer = peer; s.Source = source; s.Flags = flags; s.Chamber = chamber; s.Timer = timer;
            s.Calls.Clear();
            return true;
        }

        public static void ExitLocation()
        {
            if (_depth <= 0) return;
            var s = _scopes[--_depth];
            bool presence = (s.Flags & MassEventFlags.Trap) != 0 && (s.Flags & (MassEventFlags.Enter | MassEventFlags.Exit)) != 0;
            if (s.Calls.Count == 0 && !presence) return;
            var calls = s.Calls.ToArray();
            s.Calls.Clear();
            if (s.Timer != null)
            {
                if (s.Timer.Repeats && s.Timer.Sent) return;
                s.Timer.Sent = true;
            }
            Report(s, calls);
        }

        private static void Report(Scope s, MassCall[] calls)
        {
            if (!Net.Active) return;
            Events++;
            if (Net.IsHost)
            {
                if (s.Chamber) Chamber(s.Peer, calls);
                else MassTeam.OnEvent(s.Peer, s.Source, s.Flags, calls);
                return;
            }
            if (s.Peer != Net.LocalPeer) return;
            Net.Send(new MassEventMsg { Source = s.Source, Flags = (byte)s.Flags, Chamber = s.Chamber, Calls = calls }, Target.Host, Delivery.Reliable);
        }

        internal static void OnEventMsg(MassEventMsg m, MessageContext ctx)
        {
            if (!Net.IsHost || ctx.IsLocal || m.Calls == null) return;
            if (m.Chamber) Chamber(ctx.Sender, m.Calls);
            else MassTeam.OnEvent(ctx.Sender, m.Source, (MassEventFlags)m.Flags, m.Calls);
        }

        private static void Chamber(byte peer, MassCall[] calls)
        {
            var p = PlayerRegistry.Get(peer);
            if (p == null || !p.Alive || DEN_DeathFloor.instance == null) return;
            foreach (var c in calls)
                if (c.IsHeight && !float.IsNaN(c.Value) && !float.IsInfinity(c.Value) && c.Value < MassTeam.World.Height) MassTeam.Plan.Session(c);
        }

        public static bool InLocation => _depth > 0;
        public static byte LocationPeer => _depth > 0 ? _scopes[_depth - 1].Peer : NetConst.InvalidPeer;
        internal static MassScopes.TimerOwner LocationTimer => _depth > 0 ? _scopes[_depth - 1].Timer : null;
        internal static MassSource LocationSource => _depth > 0 ? _scopes[_depth - 1].Source : default;
        internal static MassEventFlags LocationFlags => _depth > 0 ? _scopes[_depth - 1].Flags : MassEventFlags.None;

        public static byte PeerOf(Collider other) => Interact.TriggerActor.PeerOf(other);


        internal static void Clear()
        {
            MassTeam.Clear();
            _endedTakeovers.Clear();
            _state = null;
            Events = Sessions = ProxyIgnored = ClientDropped = 0;
        }

        internal static void ForgetPeer(byte peer) => MassTeam.Plan.Forget(peer);

        internal static void AfterConsoleActive(DEN_DeathFloor f)
        {
            if (!Net.IsHost || f == null) return;
            Session(MassCmd.SetActive, MassNet.Active(f) ? 1f : 0f);
        }


        private const float PushAwayMargin = 60f;
        private static readonly HashSet<int> _endedTakeovers = new HashSet<int>();

        internal static bool TakeoverEnded(UT_GooTakeover t) => _endedTakeovers.Contains(t.GetInstanceID());

        internal static bool EndTakeovers(Component from)
        {
            var level = from != null ? from.GetComponentInParent<M_Level>(true) : null;
            if (level == null) return false;
            var takeovers = level.GetComponentsInChildren<UT_GooTakeover>(true);
            foreach (var t in takeovers) _endedTakeovers.Add(t.GetInstanceID());
            return takeovers.Length > 0;
        }

        internal static void PushAway(DEN_DeathFloor f, float worldY)
        {
            foreach (var p in PlayerRegistry.InRun) if (p != null && p.Alive) worldY = Mathf.Min(worldY, p.Position.y - PushAwayMargin);
            float from = f.transform.position.y;
            if (worldY < from) f.SetHeight(worldY);
            CtLog.Info($"[Entities] mass pushed away at once: y {from:0.0} -> {f.transform.position.y:0.0}");
        }

        internal static void AdoptForAll(byte from)
        {
            if (!Net.IsHost) return;
            for (int i = 0; i < _depth; i++)
            {
                var s = _scopes[i];
                if (s.Peer != from || s.Calls.Count == 0) continue;
                var calls = s.Calls.ToArray();
                s.Calls.Clear();
                Report(s, calls);
            }
            MassTeam.TakeAll(from);
        }


        internal static bool Local(MassCmd cmd, float v, ushort level = 0)
        {
            if (!Net.Active || _applying) return true;
            bool objectCmd = cmd == MassCmd.SetObjectActive;
            if (Net.IsClient)
            {
                if (Net.Suppressed) return !objectCmd;
                if (InLocation)
                {
                    if (LocationPeer == Net.LocalPeer) Collect(cmd, v, level); else ClientDropped++;
                    return false;
                }
                if (ClimbTogether.Game.Interact.InteractScope.Mirroring || GooTriggerDepth > 0 || TimerDepth > 0)
                {
                    ClientDropped++;
                    return false;
                }
                if (cmd != MassCmd.SetLevelMult) Net.Send(new MassCommandMsg { Cmd = (byte)cmd, Value = v }, Target.Host, Delivery.Reliable);
                return false;
            }
            if (InLocation && !ClimbTogether.Game.Interact.Doors.InGatedChain)
            {
                var s = _scopes[_depth - 1];
                if (s.Peer == Net.LocalPeer || s.Timer != null) Collect(cmd, v, level); else ProxyIgnored++;
                return false;
            }
            Session(cmd, v, level);
            return false;
        }

        private static void Collect(MassCmd cmd, float v, ushort level)
        {
            var s = _scopes[_depth - 1];
            if (s.Chamber && cmd == MassCmd.SetObjectActive) return;
            s.Calls.Add(new MassCall(cmd, v, level));
        }

        internal static void OnCommand(MassCommandMsg m, MessageContext ctx)
        {
            if (!Net.IsHost || ctx.IsLocal || DEN_DeathFloor.instance == null) return;
            var p = PlayerRegistry.Get(ctx.Sender);
            if (p != null && !p.Alive) return;
            var cmd = (MassCmd)m.Cmd;
            if (cmd != MassCmd.Raise && !MassTeam.Plan.Relieves(new[] { new MassCall(cmd, m.Value) }))
            {
                CtLog.Info($"[Entities] mass {cmd}({m.Value:0.##}) from #{ctx.Sender} ignored: it comes from no trigger and would help the mass");
                return;
            }
            Session(cmd, m.Value);
        }

        internal static void Session(MassCmd cmd, float v, ushort level = 0)
        {
            var f = DEN_DeathFloor.instance;
            if (!Net.IsHost || f == null || float.IsNaN(v) || float.IsInfinity(v) || cmd > MassCmd.SetLevelMult || cmd == MassCmd.SetVisual) return;
            Sessions++;
            var call = new MassCall(cmd, v, level);
            CtLog.Info($"[Entities] mass {call} session-wide");
            MassTeam.Plan.Session(call);
            Enforce(f);
        }

        internal static void ResolveFor(byte peer, out bool active, out bool obj, out float speedMult) => MassTeam.Plan.Project(peer, out active, out obj, out speedMult);

        internal static void Enforce(DEN_DeathFloor f)
        {
            if (f == null) return;
            var plan = MassTeam.Plan;
            bool flag = plan.Active && plan.Object;
            float mult = plan.SpeedMult;
            bool wakes = flag && mult > 0.01f && (!MassNet.Active(f) || MassNet.SpeedMult(f) <= 0.01f);
            using (Applying())
            {
                if (MassNet.Active(f) != flag && !Recentering(f)) f.SetActive(flag);
                if (!Mathf.Approximately(MassNet.SpeedMult(f), mult)) f.SetSpeedMultiplier(mult);
                if (MassNet.Rubberband(f) != plan.Rubberband) f.SetRubberbandActive(plan.Rubberband);
            }
            MassNet.ApplyObjectVisual(f, plan.Object);
            if (wakes && !Recentering(f)) MassCatchUp.Begin(f);
            string state = $"active {plan.Active} object {plan.Object} speedMult {mult:0.##} rubberband {plan.Rubberband}";
            if (state == _state) return;
            if (_state != null) CtLog.Info($"[Entities] mass state: {state}");
            _state = state;
        }

        internal static void AfterSaveLoad(DEN_DeathFloor f, DEN_DeathFloor.SaveData data)
        {
            if (!Net.IsHost || f == null || data == null) return;
            CtLog.Info($"[Entities] mass restored from the save: active={data.active} speedMult={data.speedMult:0.##}; the gate takes it as the session state");
            MassTeam.Plan.ForgetWorld();
            Session(MassCmd.SetSpeedMult, data.speedMult);
            Session(MassCmd.SetActive, data.active ? 1f : 0f);
        }

        public static string Describe() => $"gate events {Events} session {Sessions} waiting {MassTeam.Plan.Pendings} proxyIgnored {ProxyIgnored} clientDropped {ClientDropped} {MassScopes.Describe()}";

        public static string DescribeState()
        {
            var f = DEN_DeathFloor.instance;
            if (f == null) return "no mass";
            var chased = MassControl.ChaseTarget();
            return $"y {f.transform.position.y:0.0} active {MassNet.Active(f)} object {ObjectActive} canKill {MassNet.CanKill(f)} started {MassNet.HasStarted(f)} speed {f.speed:0.###} speedMult {MassNet.SpeedMult(f):0.##} rubber {MassNet.Rubberband(f)}" +
                   $" | plan {MassTeam.Plan.Describe()} | chases {(chased != null ? chased.ToString() : "-")} | {Describe()}";
        }
    }

    internal static class MassCatchUp
    {
        private const float FarMeters = 60f, MaxMetersPerSecond = 25f;
        private static bool _running;
        private static float _before;

        internal static void Begin(DEN_DeathFloor f)
        {
            _running = Gap(f) > FarMeters;
            if (_running) CtLog.Info($"[Entities] mass wakes up {Gap(f):0} m below: it catches up at {MaxMetersPerSecond:0} m/s at most");
        }

        private static float Gap(DEN_DeathFloor f)
        {
            var p = MassControl.ChaseTarget();
            return p != null ? p.Position.y - f.transform.position.y : 0f;
        }

        internal static void BeforeUpdate(DEN_DeathFloor f) => _before = f.transform.position.y;

        internal static void AfterUpdate(DEN_DeathFloor f)
        {
            if (!_running) return;
            if (Gap(f) <= FarMeters || CL_GameManager.HasActiveFlag("masshuntplayer") || MassControl.BuffFor(0f, "limitMassDistance") > 0f) { _running = false; return; }
            var pos = f.transform.position;
            float limit = _before + MaxMetersPerSecond * Time.deltaTime;
            if (pos.y <= limit) return;
            pos.y = limit;
            f.transform.position = pos;
        }

        internal static void Clear() => _running = false;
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

        [HarmonyPatch(typeof(UT_GooController), nameof(UT_GooController.MoveToTransformHeight))]
        [HarmonyPrefix]
        private static bool ControllerMoveToP(UT_GooController __instance, Transform __0) =>
            !Net.Active || __0 == null || !MassGate.EndTakeovers(__instance) || MassGate.Local(MassCmd.PushAway, OffsetFree(__0.position.y));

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
        [HarmonyPrefix] private static void ChamberEnterP(out bool __state) => __state = MassGate.EnterLocation(Net.LocalPeer, null, MassEventFlags.None, chamber: true);
        [HarmonyPatch(typeof(UT_ChamberLoader), nameof(UT_ChamberLoader.EnterChamber))]
        [HarmonyFinalizer] private static Exception ChamberEnterF(bool __state, Exception __exception) { if (__state) MassGate.ExitLocation(); return __exception; }
        [HarmonyPatch(typeof(UT_ChamberLoader), nameof(UT_ChamberLoader.LeaveChamber))]
        [HarmonyPrefix] private static void ChamberLeaveP(out bool __state) => __state = MassGate.EnterLocation(Net.LocalPeer, null, MassEventFlags.None, chamber: true);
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
                MassControl.CaptureHostZoneMult(__0);
                return false;
            }
            if (Net.IsClient && __instance.gameObject.activeInHierarchy) MassControl.CaptureClientFrameMult(__0);
            return true;
        }


        [HarmonyPatch(typeof(DEN_DeathFloor), nameof(DEN_DeathFloor.LoadDataFromSave))]
        [HarmonyPostfix]
        private static void LoadFromSavePostfix(DEN_DeathFloor __instance, DEN_DeathFloor.SaveData gooData)
        {
            try { MassGate.AfterSaveLoad(__instance, gooData); } catch (Exception e) { CtLog.Warn("[Entities] mass save load: " + e.Message); }
        }

        [HarmonyPatch(typeof(DEN_DeathFloor), nameof(DEN_DeathFloor.DeathGooToggle))]
        [HarmonyPostfix]
        private static void ConsoleStopPostfix(DEN_DeathFloor __instance) => MassGate.AfterConsoleActive(__instance);

        [HarmonyPatch(typeof(DEN_DeathFloor), nameof(DEN_DeathFloor.DeathGooGoAway))]
        [HarmonyPostfix]
        private static void ConsoleGoAwayPostfix(DEN_DeathFloor __instance) => MassGate.AfterConsoleActive(__instance);

        [HarmonyPatch(typeof(DEN_DeathFloor), nameof(DEN_DeathFloor.GetSaveData))]
        [HarmonyPostfix]
        private static void SaveDataPostfix(DEN_DeathFloor.SaveData __result)
        {
            if (!Net.IsHost || __result == null) return;
            MassGate.ResolveFor(Net.LocalPeer, out bool active, out bool obj, out __result.speedMult);
            __result.active = active && obj;
        }

        [HarmonyPatch(typeof(ENV_WarpFissure), nameof(ENV_WarpFissure.OnBlinkTeleport))]
        [HarmonyPrefix]
        private static void FissureP(ENV_WarpFissure __instance, out bool __state) =>
            __state = Net.Active && MassGate.EnterLocation(MassGate.InLocation ? MassGate.LocationPeer : Net.LocalPeer, __instance, MassEventFlags.Shortcut);
        [HarmonyPatch(typeof(ENV_WarpFissure), nameof(ENV_WarpFissure.OnBlinkTeleport))]
        [HarmonyFinalizer]
        private static Exception FissureF(bool __state, Exception __exception) { if (__state) MassGate.ExitLocation(); return __exception; }

        [HarmonyPatch(typeof(UT_GooTakeover), "Update")]
        [HarmonyPrefix]
        private static bool TakeoverPrefix(UT_GooTakeover __instance)
        {
            if (__instance == null || !__instance.active) return true;
            if (MassGate.TakeoverEnded(__instance)) return false;
            if (!Net.Active) return true;
            if (Net.IsClient) return false;
            var chased = MassControl.ChaseTarget();
            if (chased == null || chased.IsLocal) return true;
            ushort lvl = LevelSpace.LevelOf(__instance.transform);
            return lvl != LevelSpace.NoLevel && lvl == chased.Level;
        }
    }
}
