using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection.Emit;
using ClimbTogether.Game.Players;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.World
{
    internal static class HadalDiverSync
    {

        private static readonly Dictionary<int, bool> _localRadius = new Dictionary<int, bool>();
        private static readonly Dictionary<int, bool> _localZone = new Dictionary<int, bool>();
        public static int ProxyZoneSkips, KillFloorsIgnored;
        private const float PullGraceSeconds = 45f;
        private static float _pullAt = -1f;
        private static int _exitScope, _ride;
        private static DEN_HadalDiver _tailOf;
        private static UT_PlayerTriggerRadius _tail;

        private const float SendPeriod = 0.5f;
        private const float MinSpeed = 0.5f, MaxSpeed = 4f, SpeedPerLag = 2f;
        private const float LoggedLag = 0.1f, MaxTransit = 1f;
        private const uint MaxSegments = 64;
        private const float EmptySeconds = 2f;

        private static DEN_HadalDiver _diver;
        private static Animator _animator;
        private static UT_ChamberLoader _domain;
        private static NetId _id;
        private static float _elapsed, _lag, _baseSpeed, _nextSend;
        private static double _elapsedAt;
        private static bool _dived;
        private static float _riddenAt;

        public static bool InExit => _exitScope > 0;

        public static void Reset()
        {
            _localRadius.Clear();
            _localZone.Clear();
            _exitScope = 0;
            _pullAt = -1f;
            _ride++;
            _tailOf = null;
            _tail = null;
            StopMotion();
        }

        private static uint RunId => RunLifecycle.CurrentRunId;

        public static void OnDiverStart(DEN_HadalDiver d)
        {
            if (!Net.Active || d == null) return;
            var g = GeneratorOf(d);
            if (g != null && g.unparentAndDestroyAfterSwitch && g.transform.parent != null) g.transform.parent = null;
            int safe = 0;
            foreach (var m in d.GetComponentsInChildren<UT_PlayerForceMover>(true))
                if (m != null && !m.resetFallingDistance && m.activePlayerGravity <= 0f && m.playerPullForce > 0f) { m.resetFallingDistance = true; safe++; }
            if (safe > 0) CtLog.Info($"[Diver] {safe} pull mover(s) now reset the fall height while they pull: no fall death on the way to the diver");
            CtLog.Info($"[Diver] hadal diver {(StaticIds.TryGet(d.transform, out var a) ? a.ToString() : "(no id)")} started here ({d.segments?.Count ?? 0} segments, generator {(g != null ? g.name : "none")})");
            BeginMotion(d);
            Plugin.StartRoutine(WatchRide(d, ++_ride));
        }

        public static bool TrySeed(DEN_HadalDiver d, out int seed)
        {
            seed = 0;
            if (!Net.Active || d == null || !StaticIds.TryGet(d.transform, out var id)) return false;
            seed = (int)(id.Value * 2654435761u ^ RunId * 40503u);
            return true;
        }

        public static bool ExitPrefix(DEN_HadalDiver d)
        {
            var g = GeneratorOf(d);
            if (g != null && g.unparentAndDestroyAfterSwitch && g.transform.parent != null) g.transform.parent = null;
            var loader = d.GetComponent<UT_ChamberLoader>();
            if (loader != null && GameFields.ChamberLoaderSpawned != null && GameFields.ChamberLoaderSpawned(loader) != null) return true;
            CtLog.Info("[Diver] exit without the domain chamber here: generating directly");
            if (g != null) g.Generate();
            d.DestroyDiver();
            return false;
        }

        public static void EnterExit() => _exitScope++;
        public static void LeaveExit() { if (_exitScope > 0) _exitScope--; }

        public static bool IsLocalOnlyRadius(UT_PlayerTriggerRadius pr)
        {
            if (pr == null) return false;
            int key = pr.GetInstanceID();
            if (!_localRadius.TryGetValue(key, out var v))
                _localRadius[key] = v = pr.GetComponentInParent<DEN_HadalDiver>(true) != null;
            return v;
        }

        public static void OnPullToTail()
        {
            if (!Net.Active) return;
            _pullAt = Time.time;
            CtLog.Info("[Diver] the local player is pulled to the tail: falling kill floors spare them until they reach it");
        }

        private static IEnumerator WatchRide(DEN_HadalDiver d, int ride)
        {
            var loader = d.GetComponent<UT_ChamberLoader>();
            var entrance = FindEntrance(d, loader);
            var tail = TailRadius(d);
            bool riding = false, reached = false, passed = false, admitted = false;
            while (d != null && _ride == ride)
            {
                yield return null;
                if (d == null) yield break;
                if (!d.gameObject.activeInHierarchy || tail == null) continue;
                if (entrance != null && !passed)
                {
                    bool inside = Contains(entrance, tail.transform.position);
                    passed = reached && !inside;
                    reached |= inside;
                }
                var me = ENT_Player.GetPlayer();
                if (me == null || me.dead || DeathFlow.LocalDead) continue;
                if (loader != null && GameFields.ChamberLoaderSpawned != null && GameFields.ChamberLoaderSpawned(loader) != null)
                {
                    Plugin.StartRoutine(GuardDomain(d, loader, ride));
                    yield break;
                }
                if (!riding)
                {
                    if (!GameFields.TriggerRadiusHasRun(tail))
                    {
                        if (!IsOn(d, me) || !IsCarried(d, me)) continue;
                        CtLog.Info("[Diver] the local player holds on to the diver away from the boarding point: boarding them");
                        try { GameFields.StepLocalRadius(tail, true, tail.transform.position, e => e.Invoke()); }
                        catch (Exception e) { CtLog.Error("[Diver] boarding", e); }
                    }
                    riding = true;
                    _pullAt = -1f;
                    CtLog.Info($"[Diver] the local player boarded ({Vector3.Distance(me.transform.position, tail.transform.position):0} m from the boarding point, entrance {(passed ? "already passed" : "ahead")}): riding the diver");
                }
                if (!passed || admitted || !IsOn(d, me)) continue;
                admitted = true;
                CtLog.Info("[Diver] the local player rides past the domain entrance: letting them in");
                try { entrance.OnEnter(true); }
                catch (Exception e) { CtLog.Error("[Diver] late entrance", e); }
            }
        }

        private static bool IsOn(DEN_HadalDiver d, ENT_Player me)
        {
            var under = me.GetSoftParent();
            if (under != null && under.IsParented() && under.GetParent().IsChildOf(d.transform)) return true;
            if (me.hands == null) return false;
            foreach (var hand in me.hands)
                if (hand != null && hand.IsHanging() && hand.holdTarget != null && hand.holdTarget.IsChildOf(d.transform)) return true;
            return false;
        }

        private static bool IsCarried(DEN_HadalDiver d, ENT_Player me)
        {
            foreach (var zone in d.GetComponentsInChildren<UT_SoftParentZone>())
                if (zone.IsPositionInBounds(me.transform.position)) return true;
            return false;
        }

        private static UT_TriggerZone FindEntrance(DEN_HadalDiver d, UT_ChamberLoader loader)
        {
            if (loader == null) return null;
            foreach (var zone in d.GetComponentsInChildren<UT_TriggerZone>(true))
                for (int i = 0; zone.onEnter != null && i < zone.onEnter.GetPersistentEventCount(); i++)
                    if (zone.onEnter.GetPersistentTarget(i) == loader && zone.onEnter.GetPersistentMethodName(i) == nameof(UT_ChamberLoader.EnterChamber)) return zone;
            return null;
        }

        private static bool Contains(UT_TriggerZone zone, Vector3 point)
        {
            var box = zone.GetComponent<BoxCollider>();
            return box != null && new Bounds(box.center, box.size).Contains(zone.transform.InverseTransformPoint(point));
        }

        private static IEnumerator GuardDomain(DEN_HadalDiver d, UT_ChamberLoader loader, int ride)
        {
            CtLog.Info("[Diver] the local player entered the diver domain: no fall death until the exit");
            while (d != null && _ride == ride)
            {
                var me = ENT_Player.GetPlayer();
                if (me == null || me.dead || DeathFlow.LocalDead) yield break;
                if (loader == null || GameFields.ChamberLoaderSpawned(loader) == null) yield break;
                me.ResetFallingHeight();
                yield return new WaitForSeconds(0.2f);
            }
        }

        private static UT_PlayerTriggerRadius TailRadius(DEN_HadalDiver d)
        {
            if (_tailOf != d)
            {
                _tailOf = d;
                _tail = FindTailRadius(d);
            }
            return _tail;
        }

        private static UT_PlayerTriggerRadius FindTailRadius(DEN_HadalDiver d)
        {
            foreach (var r in d.GetComponentsInChildren<UT_PlayerTriggerRadius>(true))
            {
                if (r == null || r.enterEvent == null) continue;
                for (int i = 0; i < r.enterEvent.GetPersistentEventCount(); i++)
                    if (r.enterEvent.GetPersistentMethodName(i) == nameof(UT_HadalDiverController.ToggleSoftParentZones)) return r;
            }
            return null;
        }

        public static bool SparesFromKillFloor(UT_InstantDeath kill, Collider other)
        {
            if (!Net.Active || _pullAt < 0f || kill == null || other == null || kill.type != "falling") return false;
            var d = DEN_HadalDiver.instance;
            if (d == null || !d.gameObject.activeInHierarchy || Time.time - _pullAt > PullGraceSeconds) { _pullAt = -1f; return false; }
            var tail = TailRadius(d);
            if (tail != null && GameFields.TriggerRadiusHasRun(tail)) { _pullAt = -1f; return false; }
            var p = other.GetComponentInParent<ENT_Player>();
            if (p == null || p != ENT_Player.GetPlayer()) return false;
            KillFloorsIgnored++;
            CtLog.Info($"[Diver] '{kill.name}' ignored: the local player is on the way to the diver");
            return true;
        }

        public static bool IgnoresCollider(UT_TriggerZone tz, Collider other)
        {
            if (!Net.Active || tz == null || other == null || !IsLocalOnlyZone(tz)) return false;
            byte peer = Interact.TriggerActor.PeerOf(other);
            if (peer == Interact.TriggerActor.None || peer == Net.LocalPeer) return false;
            ProxyZoneSkips++;
            return true;
        }

        private static bool IsLocalOnlyZone(UT_TriggerZone tz)
        {
            int key = tz.GetInstanceID();
            if (_localZone.TryGetValue(key, out var v)) return v;
            v = tz.GetComponentInParent<DEN_HadalDiver>(true) != null || TargetsDiver(tz.onEnter) || TargetsDiver(tz.onExit);
            _localZone[key] = v;
            if (v) CtLog.Info($"[Diver] zone '{tz.name}' reacts to the local player only");
            return v;
        }

        private static bool TargetsDiver(UnityEngine.Events.UnityEventBase ev)
        {
            if (ev == null) return false;
            for (int i = 0; i < ev.GetPersistentEventCount(); i++)
            {
                var t = ev.GetPersistentTarget(i);
                if (t is DEN_HadalDiver || t is UT_HadalDiverController) return true;
                if (t is Component c && c != null && c.GetComponent<DEN_HadalDiver>() != null) return true;
            }
            return false;
        }

        public static void LocalRadiusTick(UT_PlayerTriggerRadius pr)
        {
            if (pr.runOnce && GameFields.TriggerRadiusHasRun(pr)) return;
            var me = ENT_Player.GetPlayer();
            if (CL_GameManager.gMan == null || me == null) return;
            bool alive = !me.dead && !DeathFlow.LocalDead;
            GameFields.StepLocalRadius(pr, alive, me.transform.position, e => e.Invoke());
        }

        internal static UT_BranchGenerator GeneratorOf(DEN_HadalDiver d)
        {
            if (d == null) return null;
            var ev = d.exitEvent;
            if (ev != null)
                for (int i = 0; i < ev.GetPersistentEventCount(); i++)
                    if (ev.GetPersistentTarget(i) is UT_BranchGenerator g) return g;
            return d.GetComponentInChildren<UT_BranchGenerator>(true);
        }

        public static void Init() => Net.On<HadalDiverClockMsg>(OnClock);

        private static void StopMotion()
        {
            if (_animator != null) _animator.speed = _baseSpeed;
            _diver = null;
            _animator = null;
            _domain = null;
            _id = NetId.None;
            _elapsed = _lag = _nextSend = 0f;
            _dived = false;
        }

        private static void BeginMotion(DEN_HadalDiver d)
        {
            StopMotion();
            if (!StaticIds.TryGet(d.transform, out _id)) return;
            _diver = d;
            _animator = d.GetComponent<Animator>();
            _domain = d.GetComponent<UT_ChamberLoader>();
            _baseSpeed = _animator != null ? _animator.speed : 1f;
            _elapsedAt = Net.Time;
        }

        public static void Tick()
        {
            if (!Net.Active || _diver == null) return;
            RemoveEmptyDiver();
            float speed = Mathf.Clamp(1f + _lag * SpeedPerLag, MinSpeed, MaxSpeed);
            float dt = Time.deltaTime;
            _elapsed += dt * speed;
            _elapsedAt = Net.Time;
            _lag -= dt * (speed - 1f);
            if (_animator != null) _animator.speed = _baseSpeed * speed;
            if (!Net.IsHost || Time.unscaledTime < _nextSend) return;
            _nextSend = Time.unscaledTime + SendPeriod;
            Net.Send(new HadalDiverClockMsg { Diver = _id, Elapsed = _elapsed }, Target.Others, Delivery.Unreliable);
        }

        private static void RemoveEmptyDiver()
        {
            if (_domain != null && GameFields.ChamberLoaderSpawned(_domain) != null) _dived = true;
            else if (_dived && !Spectator.InKillcam && !IsRidden())
            {
                if (Time.time - _riddenAt < EmptySeconds) return;
                _dived = false;
                CtLog.Info("[Diver] nobody rides the diver the local player died on: removing it here");
                _diver.DestroyDiver();
                return;
            }
            _riddenAt = Time.time;
        }

        private static bool IsRidden()
        {
            var me = ENT_Player.GetPlayer();
            if (!Spectator.IsOutOfPlay(me) && IsOn(_diver, me)) return true;
            foreach (var rp in RemotePlayers.All.Values)
                if (rp.Resolved && !rp.PoseDead && IsSegment(rp.Current.Carrier)) return true;
            return false;
        }

        private static void OnClock(HadalDiverClockMsg m, MessageContext ctx)
        {
            if (Net.IsHost || !ctx.FromHost || _diver == null || m.Diver != _id || float.IsNaN(m.Elapsed) || float.IsInfinity(m.Elapsed)) return;
            float transit = Time.timeScale > 0f ? Mathf.Clamp((float)(_elapsedAt - ctx.SentTime), -MaxTransit, MaxTransit) : 0f;
            float before = _lag;
            _lag = m.Elapsed + transit - _elapsed;
            if (Mathf.Abs(_lag) > LoggedLag && Mathf.Abs(before) <= LoggedLag)
                CtLog.Info($"[Diver] the swim here is {_lag:+0.00;-0.00} s off the host's: catching up");
        }

        public static float SwimTime() => Net.Active && _diver != null ? _elapsed : Time.time;

        public static bool IsSegment(NetId id) => id.IsStatic && id.Index >= NetId.MaxIndex - MaxSegments;

        public static bool TryGetSegment(Transform part, out NetId id, out Transform segment)
        {
            id = NetId.None;
            segment = null;
            if (_diver == null || part == null || !part.IsChildOf(_diver.transform)) return false;
            for (int i = 0; i < _diver.segments.Count && i < MaxSegments; i++)
            {
                var s = _diver.segments[i];
                if (s == null || !part.IsChildOf(s.transform)) continue;
                id = NetId.Static(_id.LevelInstance, NetId.MaxIndex - 1u - (uint)i);
                segment = s.transform;
                return true;
            }
            return false;
        }

        public static bool TryResolveSegment(NetId id, out Transform segment)
        {
            segment = null;
            if (_diver == null || !IsSegment(id) || id.LevelInstance != _id.LevelInstance) return false;
            int i = (int)(NetId.MaxIndex - 1u - id.Index);
            if (i >= _diver.segments.Count || _diver.segments[i] == null) return false;
            segment = _diver.segments[i].transform;
            return true;
        }

        public static Transform NearestSegmentInDomain(Vector3 position)
        {
            if (_diver == null || _domain == null || GameFields.ChamberLoaderSpawned(_domain) == null) return null;
            Transform best = null;
            float bestSqr = float.MaxValue;
            foreach (var s in _diver.segments)
            {
                if (s == null) continue;
                float sqr = (s.transform.position - position).sqrMagnitude;
                if (sqr >= bestSqr) continue;
                bestSqr = sqr;
                best = s.transform;
            }
            return best;
        }
    }

    [NetMessage(MsgIds.WorldBase + 20, HostOnly = true)]
    public struct HadalDiverClockMsg : INetMessage
    {
        public NetId Diver;
        public float Elapsed;
        public void Write(BitWriter w) { Diver.Write(w); w.WriteFloat(Elapsed); }
        public void Read(BitReader r) { Diver = NetId.Read(r); Elapsed = r.ReadFloat(); }
    }

    public sealed class HadalDiverModule : CtModule
    {
        public override string Name => "HadalDiver";
        public override int Order => 6;
        public override void Init() => HadalDiverSync.Init();
        public override void Update() => HadalDiverSync.Tick();
        public override void OnSceneLoaded(string sceneName) => HadalDiverSync.Reset();
        public override void OnSessionEnded(string reason) => HadalDiverSync.Reset();
    }

    [HarmonyPatch(typeof(DEN_HadalDiver), nameof(DEN_HadalDiver.GenerateDiver))]
    internal static class Patch_DEN_HadalDiver_GenerateDiver
    {
        private static void Prefix(DEN_HadalDiver __instance, out UnityEngine.Random.State? __state)
        {
            __state = null;
            if (!HadalDiverSync.TrySeed(__instance, out int seed)) return;
            __state = UnityEngine.Random.state;
            UnityEngine.Random.InitState(seed);
        }

        private static Exception Finalizer(UnityEngine.Random.State? __state, Exception __exception)
        {
            if (__state.HasValue) UnityEngine.Random.state = __state.Value;
            return __exception;
        }
    }

    [HarmonyPatch(typeof(DEN_HadalDiver), "Start")]
    internal static class Patch_DEN_HadalDiver_Start
    {
        private static void Postfix(DEN_HadalDiver __instance) => HadalDiverSync.OnDiverStart(__instance);
    }

    [HarmonyPatch(typeof(DEN_HadalDiver), nameof(DEN_HadalDiver.ExitDiver))]
    internal static class Patch_DEN_HadalDiver_ExitDiver
    {
        private static bool Prefix(DEN_HadalDiver __instance, out bool __state)
        {
            __state = false;
            if (!Net.Active) return true;
            __state = true;
            HadalDiverSync.EnterExit();
            try { return HadalDiverSync.ExitPrefix(__instance); }
            catch (Exception e) { CtLog.Error("[Diver] exit", e); return true; }
        }

        private static Exception Finalizer(bool __state, Exception __exception)
        {
            if (__state) HadalDiverSync.LeaveExit();
            return __exception;
        }
    }

    [HarmonyPatch(typeof(DEN_HadalDiver), nameof(DEN_HadalDiver.PullPlayerToTail))]
    internal static class Patch_DEN_HadalDiver_PullPlayerToTail
    {
        private static void Postfix() => HadalDiverSync.OnPullToTail();
    }

    [HarmonyPatch(typeof(UT_InstantDeath), "OnTriggerEnter")]
    internal static class Patch_UT_InstantDeath_OnTriggerEnter_Diver
    {
        private static bool Prefix(UT_InstantDeath __instance, UnityEngine.Collider other)
        {
            try { return !HadalDiverSync.SparesFromKillFloor(__instance, other); }
            catch (Exception e) { CtLog.Error("[Diver] kill floor", e); return true; }
        }
    }

    [HarmonyPatch(typeof(UT_BranchGenerator), nameof(UT_BranchGenerator.MovePlayerIntoBranch))]
    internal static class Patch_UT_BranchGenerator_MovePlayerIntoBranch
    {
        private static bool Prefix() => !Net.Active;
    }

    [HarmonyPatch(typeof(UT_PlayerTriggerRadius), "FixedUpdate")]
    internal static class Patch_UT_PlayerTriggerRadius_FixedUpdate_Transit
    {
        [HarmonyPriority(Priority.Last)]
        private static bool Prefix(UT_PlayerTriggerRadius __instance)
        {
            if (!Net.Active || !HadalDiverSync.IsLocalOnlyRadius(__instance)) return true;
            try { HadalDiverSync.LocalRadiusTick(__instance); }
            catch (Exception e) { CtLog.Error("[Diver] radius", e); }
            return false;
        }
    }

    [HarmonyPatch(typeof(DEN_HadalDiver), "Movement")]
    internal static class Patch_DEN_HadalDiver_Movement
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var localTime = AccessTools.PropertyGetter(typeof(UnityEngine.Time), nameof(UnityEngine.Time.time));
            var swimTime = AccessTools.Method(typeof(HadalDiverSync), nameof(HadalDiverSync.SwimTime));
            int replaced = 0;
            foreach (var ci in instructions)
            {
                if (ci.Calls(localTime)) { ci.opcode = OpCodes.Call; ci.operand = swimTime; replaced++; }
                yield return ci;
            }
            if (replaced == 0) CtLog.Warn("[Diver] no clock reads found in the swim: the body will wave out of step between players");
        }
    }
}
