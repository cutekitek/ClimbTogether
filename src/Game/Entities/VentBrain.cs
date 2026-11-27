using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using ClimbTogether.Game.Players;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    /// <summary>
    /// Host-side brain of DEN_VentThing: the vanilla AI (LateUpdate) runs on the host as if every player were the
    /// local player.
    /// <list type="bullet">
    /// <item>Target: before every LateUpdate the reach target is re-chosen among all living players in
    /// activationDistance (nearest to the hand; switch only while nothing is held and the new player is clearly
    /// closer; players held by another arm are skipped). Remote players are targeted through their proxies, like every
    /// other host-run denizen (sight raycasts hit the proxy capsule).</item>
    /// <item>"Is it being looked at": vanilla asks ENT_Player.playerObject.camRoot.CanSeeTarget(hand, 45) (a pure view
    /// angle test). A transpiler swaps that call for <see cref="FearLook"/>: ANY living player within the vanilla
    /// distance gates (hand &lt; 15 m, body &gt; 8 m) whose own view looks at the hand makes it flee — the local
    /// camera for the host's player, the replicated head yaw/pitch for remote players. HandLocomotion's "target does
    /// not see the hand" (final strike) uses the target's view (<see cref="TargetSees"/>).</item>
    /// <item>Pull of a remote victim: vanilla PullTarget only handles the local player. <see cref="RemotePull"/> runs
    /// the same hand placement / pull force (forwarded through the proxy) and the hand-stamina / stuck release rules
    /// using the victim's replicated hanging flag (<see cref="VentVictimMsg"/>). The victim's own machine applies the
    /// grapple, gravity, hand sprite, grip drain and kill (<see cref="VentNet"/>).</item>
    /// <item>The static DEN_VentThing.playerIsGrabbed ("the player is held, other arms back off") is recomputed per
    /// arm: true only when that arm's target is held by an arm.</item>
    /// </list>
    /// </summary>
    public static class VentBrain
    {
        private static readonly AccessTools.FieldRef<DEN_VentThing, float> DistanceFromBody = AccessTools.FieldRefAccess<DEN_VentThing, float>("distanceFromBody");
        private static readonly AccessTools.FieldRef<DEN_VentThing, Vector3> StuckPosition = AccessTools.FieldRefAccess<DEN_VentThing, Vector3>("stuckPosition");
        private static readonly AccessTools.FieldRef<DEN_VentThing, float> StuckTime = AccessTools.FieldRefAccess<DEN_VentThing, float>("stuckTime");
        private static readonly AccessTools.FieldRef<DEN_VentThing, int> TargetWaypointIndex = AccessTools.FieldRefAccess<DEN_VentThing, int>("targetWaypointIndex");
        private static readonly FieldInfo ReachPathF = AccessTools.Field(typeof(DEN_VentThing), "reachPath");
        private static readonly FieldInfo PlayerIsGrabbedF = AccessTools.Field(typeof(DEN_VentThing), "playerIsGrabbed");

        public static int Retargets, FearByLocal, FearByRemote, RemotePullFrames, RemoteDrops, VictimReleases;

        private static DEN_VentThing _current;
        private static byte _looker = NetConst.InvalidPeer;
        private static readonly Dictionary<DEN_VentThing, bool> _wasRetreating = new Dictionary<DEN_VentThing, bool>();

        /// <summary>The host simulates this arm (in a session).</summary>
        private static bool Runs(DEN_VentThing v) => Net.Active && v != null && !EntityNet.IsPuppet(v);

        // ---------------------------------------------------------------- per-frame (LateUpdate prefix / postfix)

        internal static void Before(DEN_VentThing v)
        {
            if (!Runs(v)) { _current = null; return; }
            _current = v;
            _looker = NetConst.InvalidPeer;
            try
            {
                ReleaseIfVictimGone(v);
                ChooseTarget(v);
                PlayerIsGrabbedF?.SetValue(null, TargetHeld(v));
            }
            catch (Exception e) { CtLog.Debug($"[Entities] vent brain {v.name}: {e.Message}"); }
        }

        internal static void After(DEN_VentThing v)
        {
            if (_current != v) return;
            _current = null;
            bool r = VentNet.Retreating(v);
            _wasRetreating.TryGetValue(v, out bool was);
            _wasRetreating[v] = r;
            if (r && !was && _looker != NetConst.InvalidPeer)
            {
                bool local = _looker == Net.LocalPeer;
                if (local) FearByLocal++; else FearByRemote++;
                CtLog.Info($"[Entities] vent {v.name}: player #{_looker}{(local ? " (local)" : "")} looked at the arm, it flees");
            }
            if (_wasRetreating.Count > 64) _wasRetreating.Clear();
        }

        // ---------------------------------------------------------------- targets

        private static bool Usable(NetPlayer p, out Transform t, out Vector3 pos)
        {
            t = null; pos = default;
            if (p == null || !p.Alive) return false;
            if (p.IsLocal)
            {
                var lp = ENT_Player.GetPlayer();
                if (lp == null || lp.dead || Spectator.Active) return false;
                t = lp.transform; pos = t.position;
                return true;
            }
            if (p.TargetObject == null || !p.TargetObject.activeInHierarchy) return false;
            var proxy = p.TargetObject.GetComponent<GameEntity>();
            if (proxy != null && proxy.IsDead()) return false;
            t = p.TargetObject.transform; pos = t.position;
            return true;
        }

        /// <summary>Is <paramref name="peer"/> held by an arm other than <paramref name="self"/>?</summary>
        private static bool HeldByOther(DEN_VentThing self, byte peer)
        {
            var all = VentNet.AllVents;
            for (int i = 0; i < all.Count; i++)
            {
                var n = all[i];
                if (n == null || n.Vent == null || n.Vent == self) continue;
                if (n.GrabbedPeer == peer) return true;
            }
            return false;
        }

        private static bool TargetHeld(DEN_VentThing v)
        {
            var p = AIPlayer.ForTransform(v.target);
            if (p == null) return false;
            if (VentNet.HasGrabbed(v)) return true;
            return HeldByOther(v, p.Peer);
        }

        private static void ChooseTarget(DEN_VentThing v)
        {
            if (VentNet.HasGrabbed(v) || v.hand == null) return;
            Vector3 body = v.transform.position, hand = v.hand.position;
            float range = v.activationDistance;
            var cur = AIPlayer.ForTransform(v.target);
            Vector3 curPos = Vector3.zero;
            bool curOk = cur != null && Usable(cur, out _, out curPos) && !HeldByOther(v, cur.Peer);
            float curHand = curOk ? Vector3.Distance(hand, curPos) : float.MaxValue;
            bool curInRange = curOk && Vector3.Distance(body, curPos) <= range;

            NetPlayer best = null; Transform bestT = null; float bestHand = float.MaxValue;
            NetPlayer fallback = null; Transform fallbackT = null; float fallbackBody = float.MaxValue;
            var all = PlayerRegistry.All;
            for (int i = 0; i < all.Count; i++)
            {
                var p = all[i];
                if (!Usable(p, out var t, out var pos) || HeldByOther(v, p.Peer)) continue;
                float db = Vector3.Distance(body, pos);
                if (db < fallbackBody) { fallbackBody = db; fallback = p; fallbackT = t; }
                if (db > range) continue;
                float dh = Vector3.Distance(hand, pos);
                if (dh < bestHand) { bestHand = dh; best = p; bestT = t; }
            }
            if (best == null)
            {
                if (curOk) return;                                    // nobody in range: vanilla retreats from the current one
                best = fallback; bestT = fallbackT;
                if (best == null) return;
                bestHand = Vector3.Distance(hand, bestT.position);
            }
            if (best == cur && curOk) return;
            if (curInRange && bestHand > curHand * 0.8f) return;      // stick to the current target unless clearly closer
            v.SetTarget(bestT);
            Retargets++;
            CtLog.Info($"[Entities] vent {v.name}: reach target #{best.Peer} ({bestHand:0.0} m from the hand) instead of {(cur == null ? "-" : "#" + cur.Peer)}{(curOk ? $" ({curHand:0.0} m)" : " (dead, gone or held by another arm)")}");
        }

        /// <summary>A remote victim died, left or became unusable: let go (no damage).</summary>
        private static void ReleaseIfVictimGone(DEN_VentThing v)
        {
            if (!VentNet.HasGrabbed(v)) return;
            var te = VentNet.TargetEntity(v);
            if (te == null || te == (GameEntity)ENT_Player.playerObject) return;
            var p = AIPlayer.ForEntity(te);
            if (p != null && Usable(p, out _, out _)) return;
            RemoteDrops++;
            CtLog.Info($"[Entities] vent {v.name}: held player {(p == null ? "?" : "#" + p.Peer)} is gone, releasing");
            v.ReleaseGrapple();
        }

        // ---------------------------------------------------------------- views

        private static bool RemoteView(byte peer, out Vector3 eye, out Vector3 fwd)
        {
            eye = fwd = default;
            if (!RemotePlayers.All.TryGetValue(peer, out var rp) || rp == null || !rp.HasState || !rp.Resolved || rp.PoseDead) return false;
            eye = rp.Avatar != null && rp.Avatar.Visible ? rp.Avatar.HeadPosition : rp.WorldPos + Vector3.up * 1.6f;
            fwd = Quaternion.Euler(rp.Current.Pitch, rp.Current.Yaw, 0f) * Vector3.forward;
            return true;
        }

        private static bool Sees(NetPlayer p, CL_CameraControl localCam, Transform hand, float maxAngle)
        {
            if (p.IsLocal) return localCam != null && localCam.CanSeeTarget(hand, maxAngle);
            if (!RemoteView(p.Peer, out var eye, out var fwd)) return false;
            return Vector3.Angle(fwd, (hand.position - eye).normalized) < maxAngle;
        }

        /// <summary>
        /// Replaces <c>ENT_Player.playerObject.camRoot.CanSeeTarget(hand, 45f)</c> in DEN_VentThing.LateUpdate (the
        /// "flee while looked at" check): any living player in the vanilla distance gates who looks at the hand.
        /// </summary>
        public static bool FearLook(CL_CameraControl cam, Transform hand, float maxAngle)
        {
            var v = _current;
            if (v == null || hand == null) return cam != null && cam.CanSeeTarget(hand, maxAngle);
            Vector3 body = v.transform.position;
            var all = PlayerRegistry.All;
            for (int i = 0; i < all.Count; i++)
            {
                var p = all[i];
                if (!Usable(p, out _, out var pos)) continue;
                if (Vector3.Distance(hand.position, pos) >= 15f || Vector3.Distance(body, pos) <= 8f) continue;
                if (!Sees(p, cam, hand, maxAngle)) continue;
                _looker = p.Peer;
                return true;
            }
            return false;
        }

        /// <summary>Replaces the camRoot.CanSeeTarget(hand) call in DEN_VentThing.HandLocomotion: the TARGET's view.</summary>
        public static bool TargetSees(CL_CameraControl cam, Transform hand, float maxAngle)
        {
            var v = _current;
            if (v == null || hand == null) return cam != null && cam.CanSeeTarget(hand, maxAngle);
            var p = AIPlayer.ForTransform(v.target);
            if (p == null) return cam != null && cam.CanSeeTarget(hand, maxAngle);
            return Sees(p, cam, hand, maxAngle);
        }

        // ---------------------------------------------------------------- remote victim

        /// <summary>DEN_VentThing.PullTarget prefix body: false = handled here (victim is a remote player).</summary>
        internal static bool PullPrefix(DEN_VentThing v, Vector3 dir)
        {
            if (!Runs(v) || !VentNet.HasGrabbed(v)) return true;
            var te = VentNet.TargetEntity(v);
            if (te == null || te == (GameEntity)ENT_Player.playerObject) return true;
            var p = AIPlayer.ForEntity(te);
            if (p == null || p.IsLocal) return true;
            RemotePullFrames++;
            float dt = Time.deltaTime;
            TargetWaypointIndex(v) = 0;
            Vector3 zero = ReachPathF?.GetValue(v) == null ? v.transform.position - v.hand.position : dir;
            v.hand.position = v.GetTargetPosition() + zero.normalized * 1f;
            te.AddForce(zero.normalized * dt * v.pullForce);          // forwarded to the victim by the proxy
            var net = EntityNet.Of(v) as VentNet;
            bool hanging = net != null && net.VictimHanging && Time.time - net.VictimReportAt < 0.6f;
            if (hanging)
            {
                ref float st = ref VentNet.CurHandStamina(v);
                st = Mathf.Clamp(st - dt, 0f, v.handStamina);
                if (st <= 0f)
                {
                    CtLog.Info($"[Entities] vent {v.name}: hand exhausted by #{p.Peer} hanging on, drops them");
                    v.DropTarget();
                    return false;
                }
                StuckPosition(v) = v.hand.position;
            }
            else if (Vector3.Distance(StuckPosition(v), v.hand.position) < 1f)
            {
                StuckTime(v) += dt;
                if (StuckTime(v) > 5f)
                {
                    v.DropTarget();
                    StuckTime(v) = 0f;
                }
            }
            else
            {
                StuckPosition(v) = v.hand.position;
                StuckTime(v) = 0f;
            }
            return false;
        }

        internal static void OnVictimMsg(VentVictimMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal || !Net.IsHost) return;
            if (!Replicator.TryGet(m.Id, out var o) || !(o is VentNet net) || !net.HasAuthority) return;
            if (net.GrabbedPeer != ctx.Sender) return;
            net.VictimHanging = m.Hanging;
            net.VictimReportAt = Time.time;
        }

        internal static void OnReleaseMsg(VentReleaseMsg m, MessageContext ctx)
        {
            if (ctx.IsLocal || !Net.IsHost) return;
            if (!Replicator.TryGet(m.Id, out var o) || !(o is VentNet net) || !net.HasAuthority || net.Vent == null) return;
            if (net.GrabbedPeer != ctx.Sender) return;
            VictimReleases++;
            CtLog.Info($"[Entities] vent {net.name}: #{ctx.Sender} broke free on their machine (ClearGrapple), releasing");
            using (Net.Suppress()) net.Vent.ReleaseGrapple();
        }

        public static string Describe() =>
            $"vent brain retargets {Retargets} fear local {FearByLocal} remote {FearByRemote} remotePullFrames {RemotePullFrames} drops {RemoteDrops} victimReleases {VictimReleases} | victim grabs {VentNet.VictimGrabs} kills {VentNet.VictimKills} releasesSent {VentNet.VictimReleasesSent} | seen grabs {VentNet.GrabsSeen} releases {VentNet.ReleasesSeen}";
    }

    [HarmonyPatch]
    internal static class VentBrainPatches
    {
        private static readonly MethodInfo CanSee = AccessTools.Method(typeof(CL_CameraControl), nameof(CL_CameraControl.CanSeeTarget), new[] { typeof(Transform), typeof(float) });

        [HarmonyPatch(typeof(DEN_VentThing), "LateUpdate")]
        [HarmonyPrefix]
        private static void LatePrefix(DEN_VentThing __instance) => VentBrain.Before(__instance);

        [HarmonyPatch(typeof(DEN_VentThing), "LateUpdate")]
        [HarmonyFinalizer]
        private static void LateFinalizer(DEN_VentThing __instance) { try { VentBrain.After(__instance); } catch { } }

        [HarmonyPatch(typeof(DEN_VentThing), "LateUpdate")]
        [HarmonyTranspiler]
        private static IEnumerable<CodeInstruction> LateTranspiler(IEnumerable<CodeInstruction> code) =>
            Swap(code, AccessTools.Method(typeof(VentBrain), nameof(VentBrain.FearLook)), "LateUpdate");

        [HarmonyPatch(typeof(DEN_VentThing), nameof(DEN_VentThing.HandLocomotion))]
        [HarmonyTranspiler]
        private static IEnumerable<CodeInstruction> LocoTranspiler(IEnumerable<CodeInstruction> code) =>
            Swap(code, AccessTools.Method(typeof(VentBrain), nameof(VentBrain.TargetSees)), "HandLocomotion");

        private static IEnumerable<CodeInstruction> Swap(IEnumerable<CodeInstruction> code, MethodInfo with, string where)
        {
            int n = 0;
            foreach (var ci in code)
            {
                if ((ci.opcode == OpCodes.Callvirt || ci.opcode == OpCodes.Call) && ci.operand is MethodInfo mi && mi == CanSee)
                {
                    n++;
                    ci.opcode = OpCodes.Call;   // same stack: (CL_CameraControl, Transform, float) → bool
                    ci.operand = with;
                }
                yield return ci;
            }
            if (n == 0) throw new InvalidOperationException($"DEN_VentThing.{where}: CanSeeTarget call not found");
            CtLog.Debug($"[Entities] vent {where}: {n} view check(s) redirected");
        }

        [HarmonyPatch(typeof(DEN_VentThing), nameof(DEN_VentThing.PullTarget))]
        [HarmonyPrefix]
        private static bool PullPrefix(DEN_VentThing __instance, Vector3 __0) => VentBrain.PullPrefix(__instance, __0);

        /// <summary>ReleaseGrapple on a puppet (ClearGrapple on the held local player): ask the host to let go.</summary>
        [HarmonyPatch(typeof(DEN_VentThing), nameof(DEN_VentThing.ReleaseGrapple))]
        [HarmonyPrefix]
        private static bool ReleasePrefix(DEN_VentThing __instance)
        {
            if (!Net.Active || !EntityNet.IsPuppet(__instance)) return true;
            if (!Net.Suppressed && EntityNet.Of(__instance) is VentNet net) net.RequestRelease();
            return false;
        }
    }
}
