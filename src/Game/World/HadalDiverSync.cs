using System;
using System.Collections;
using System.Collections.Generic;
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
    }

    public sealed class HadalDiverModule : CtModule
    {
        public override string Name => "HadalDiver";
        public override int Order => 6;
        public override void OnSceneLoaded(string sceneName) => HadalDiverSync.Reset();
        public override void OnSessionEnded(string reason) => HadalDiverSync.Reset();
    }
}
