using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    public static class Vehicles
    {
        private static readonly Dictionary<NetId, byte> _occupant = new Dictionary<NetId, byte>();
        internal static bool ForceLocal;
        public static int Claims, Denials;

        public static void Init()
        {
            Net.On<SeatClaim>(OnClaim);
            Net.On<SeatState>((m, ctx) =>
            {
                if (!ctx.FromHost || ctx.IsLocal) return;
                if (m.Occupant == NetConst.InvalidPeer) _occupant.Remove(m.Id); else _occupant[m.Id] = m.Occupant;
            });
            Net.On<SeatDenied>(OnDenied);
        }

        public static void Reset() => _occupant.Clear();

        public static byte OccupantOf(NetId id) => _occupant.TryGetValue(id, out var p) ? p : NetConst.InvalidPeer;

        public static void OnPeerLeft(byte peer)
        {
            if (!Net.IsHost) return;
            var rm = new List<NetId>();
            foreach (var kv in _occupant) if (kv.Value == peer) rm.Add(kv.Key);
            foreach (var id in rm)
            {
                _occupant.Remove(id);
                Net.Send(new SeatState { Id = id, Occupant = NetConst.InvalidPeer }, Target.Others);
            }
        }

        internal static bool BeforeStart(VEH_ControlSeat seat)
        {
            if (!Net.Active || ForceLocal) return true;
            if (Net.Suppressed || InteractScope.LocalEffectsBlocked) return false;
            if (!InteractScope.TryGetId(seat, out var id)) return true;
            if (_occupant.TryGetValue(id, out var occ) && occ != Net.LocalPeer) return false;
            _occupant[id] = Net.LocalPeer;
            Claims++;
            if (Net.IsHost) Net.Send(new SeatState { Id = id, Occupant = Net.LocalPeer }, Target.Others);
            else Net.Send(new SeatClaim { Id = id, Claim = true }, Target.Host);
            return true;
        }

        internal static void AfterStart(VEH_ControlSeat seat, bool ran)
        {
            if (!ran || !Net.Active || Net.Suppressed) return;
            var nb = VehicleBody(seat);
            if (nb != null) nb.OnLocalGrab();
        }

        internal static bool BeforeEnd(VEH_ControlSeat seat)
        {
            if (!Net.Active || ForceLocal) return true;
            if (Net.Suppressed) return false;
            if (InteractScope.TryGetId(seat, out var id) && _occupant.TryGetValue(id, out var occ) && occ == Net.LocalPeer)
            {
                _occupant.Remove(id);
                if (Net.IsHost) Net.Send(new SeatState { Id = id, Occupant = NetConst.InvalidPeer }, Target.Others);
                else Net.Send(new SeatClaim { Id = id, Claim = false }, Target.Host);
            }
            var nb = VehicleBody(seat);
            if (nb != null) nb.OnLocalRelease();
            return true;
        }

        private static NetBody VehicleBody(VEH_ControlSeat seat)
        {
            var d = seat.GetComponentInParent<VEH_Driveable>();
            return d != null ? d.GetComponent<NetBody>() : null;
        }

        private static void OnClaim(SeatClaim m, MessageContext ctx)
        {
            if (!Net.IsHost || ctx.IsLocal) return;
            var seat = InteractScope.Resolve<VEH_ControlSeat>(m.Id);
            if (seat == null) return;
            _occupant.TryGetValue(m.Id, out var occ);
            bool occupied = _occupant.ContainsKey(m.Id);
            if (m.Claim)
            {
                if ((occupied && occ != ctx.Sender) || !InteractScope.InRange(ctx.Sender, seat.transform.position, 12f))
                {
                    Denials++;
                    Net.Send(new SeatDenied { Id = m.Id }, Target.ToPeer(ctx.Sender));
                    return;
                }
                _occupant[m.Id] = ctx.Sender;
                Net.Send(new SeatState { Id = m.Id, Occupant = ctx.Sender }, Target.Others);
            }
            else if (occupied && occ == ctx.Sender)
            {
                _occupant.Remove(m.Id);
                Net.Send(new SeatState { Id = m.Id, Occupant = NetConst.InvalidPeer }, Target.Others);
            }
        }

        private static void OnDenied(SeatDenied m, MessageContext ctx)
        {
            if (!ctx.FromHost) return;
            var seat = InteractScope.Resolve<VEH_ControlSeat>(m.Id);
            _occupant.Remove(m.Id);
            if (seat == null) return;
            ForceLocal = true;
            try { seat.EndControl(); } catch (Exception e) { CtLog.Warn("[Vehicles] deny exit: " + e.Message); }
            finally { ForceLocal = false; }
            var nb = VehicleBody(seat);
            if (nb != null) nb.OnLocalRelease();
        }

        internal static bool DriveableMayRun(VEH_Driveable d)
        {
            if (!Net.Active) return true;
            var nb = d.GetComponent<NetBody>();
            return nb == null || !nb.IsRegistered || nb.HasAuthority || nb.AuthorityPending;
        }

        public static string Describe() => $"seats occupied={_occupant.Count} claims={Claims} denials={Denials}";
    }

    public sealed class NetCrane : NetObject
    {
        private static readonly AccessTools.FieldRef<VEH_Crane, float> CurTurn = AccessTools.FieldRefAccess<VEH_Crane, float>("curTurn");
        private static readonly AccessTools.FieldRef<VEH_Crane, float> CurReel = AccessTools.FieldRefAccess<VEH_Crane, float>("curReel");
        private static readonly AccessTools.FieldRef<VEH_Crane, float> CurAngle = AccessTools.FieldRefAccess<VEH_Crane, float>("curAngle");
        private static readonly AccessTools.FieldRef<VEH_Crane, float> TetherTarget = AccessTools.FieldRefAccess<VEH_Crane, float>("tetherDistanceTarget");

        private VEH_Crane _crane;
        private VEH_Crane Crane => _crane != null ? _crane : (_crane = GetComponent<VEH_Crane>());

        public override float SendRateHz => 10f;
        public override bool CanTransferAuthority(byte requester) => false;

        public override void WriteState(BitWriter w)
        {
            var c = Crane;
            if (c == null) { w.WriteBool(false); return; }
            w.WriteBool(true);
            w.WriteFixed(CurTurn(c), 0.01f);
            w.WriteFixed(CurReel(c), 0.01f);
            w.WriteFixed(CurAngle(c), 0.05f);
            w.WriteFixed(TetherTarget(c), 0.01f);
        }

        public override void ReadState(BitReader r, double time)
        {
            if (!r.ReadBool()) return;
            float turn = r.ReadFixed(0.01f), reel = r.ReadFixed(0.01f), angle = r.ReadFixed(0.05f), tether = r.ReadFixed(0.01f);
            var c = Crane;
            if (r.Overflow || c == null || HasAuthority) return;
            CurTurn(c) = turn; CurReel(c) = reel;
            CurAngle(c) = Mathf.Abs(CurAngle(c) - angle) > 5f ? angle : Mathf.Lerp(CurAngle(c), angle, 0.5f);
            TetherTarget(c) = tether;
        }
    }

    [HarmonyPatch(typeof(VEH_ControlSeat), nameof(VEH_ControlSeat.StartControl))]
    internal static class Patch_VEH_ControlSeat_StartControl
    {
        private static bool Prefix(VEH_ControlSeat __instance, out bool __state)
        {
            __state = Vehicles.BeforeStart(__instance);
            return __state;
        }

        private static void Postfix(VEH_ControlSeat __instance, bool __state)
        {
            try { Vehicles.AfterStart(__instance, __state); } catch (Exception e) { CtLog.Error("[Vehicles] start", e); }
        }
    }

    [HarmonyPatch(typeof(VEH_ControlSeat), nameof(VEH_ControlSeat.EndControl))]
    internal static class Patch_VEH_ControlSeat_EndControl
    {
        private static bool Prefix(VEH_ControlSeat __instance) => Vehicles.BeforeEnd(__instance);
    }

    [HarmonyPatch(typeof(VEH_Driveable), "FixedUpdate")]
    internal static class Patch_VEH_Driveable_FixedUpdate
    {
        private static bool Prefix(VEH_Driveable __instance) => Vehicles.DriveableMayRun(__instance);
    }
}
