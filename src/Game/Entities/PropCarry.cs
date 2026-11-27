using System;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    /// <summary>
    /// Carrying a replicated denizen that is also a grabbable prop: a CL_Prop on the entity's own GameObject, not an
    /// item pickup ("Pickupable": ENT_Player.Interact → CL_Prop.Interact, then ENT_Player.GrabPropUpdate drags the
    /// rigidbody every frame). Audit (play-test 5): DEN_Turret (basic / heavy / rocket), bloodbugs, drones (gun, heavy,
    /// pulser, core, buddy), adenocells, sprider hoarders / swarmers. First written for turrets (play-test 3), now on
    /// every EntityNet with such a prop.
    /// <para>Play-test bug: on a client the entity is a puppet. Its rigidbody is kinematic and EntityNet re-applies the
    /// host's snapshot pose every frame, so a client's grab could never move it (hits still worked: they are forwarded).</para>
    /// <para>Fix (the host keeps simulating the turret AI): while the local player holds the turret, and afterwards until
    /// it has settled, the client simulates the body locally (non-kinematic, snapshots buffered but not applied) and
    /// streams the pose to the host (<see cref="TurretCarryMsg"/>, 20 Hz, final sample reliable). The host makes its
    /// body kinematic, follows the pose (its turret aims, shoots, gets knocked over from it), replicates it to everyone
    /// in its snapshots, and restores physics with the carrier's last velocity when the carry ends (or 1.5 s after the
    /// last sample). A stuck (wall-mounted) turret is unstuck by the vanilla grab strain on the client
    /// (CL_Prop.AddBreakingVelocity → Unstick); the first carry sample unsticks it on the host.</para>
    /// </summary>
    public partial class EntityNet
    {
        private enum Carry : byte { None, Holding, Settling }

        public static int CarrySent, CarryApplied, CarryRejected;

        // client (puppet) side
        private Carry _carry;
        private float _carryNext, _settleStart, _still, _ignoreSnapsUntil;

        // host (authority) side
        private byte _driver = NetConst.InvalidPeer;
        private float _driveLast;
        private bool _driveFinal;
        private Vector3 _dPos, _dVel, _dAngVel;
        private Quaternion _dRot;

        private const float SendInterval = 0.05f;
        private const float DriverTimeout = 1.5f;
        private const float MaxCarryReach = 12f;

        /// <summary>Root CL_Prop a player can grab and drag (not item pickups); null = not carriable.</summary>
        internal CL_Prop CarryProp { get; private set; }

        internal bool CarryActive => HasAuthority ? _driver != NetConst.InvalidPeer : _carry != Carry.None;

        private bool CarryOverride => _carry != Carry.None || Time.time < _ignoreSnapsUntil;

        private void BindCarry()
        {
            var p = Entity != null ? Entity.GetComponent<CL_Prop>() : null;
            CarryProp = p != null && Entity.GetComponent<Item_Object>() == null ? p : null;
        }

        private void CarryTick()
        {
            if (CarryProp == null || !Net.Active || !IsRegistered) return;
            try
            {
                if (HasAuthority) HostCarryUpdate();
                else ClientCarryUpdate();
            }
            catch (Exception e) { CtLog.Debug($"[Entities] carry {name}: {e.Message}"); }
        }

        private void ResetCarry()
        {
            _carry = Carry.None;
            _driver = NetConst.InvalidPeer;
            _driveFinal = false;
        }

        /// <summary>Is a hand of the local player dragging this entity's prop?</summary>
        private bool HeldBy(ENT_Player p)
        {
            if (p == null || p.hands == null) return false;
            foreach (var h in p.hands)
                if (h != null && h.grabTarget != null && h.grabTarget == CarryProp && h.interactState == ENT_Player.InteractType.grab) return true;
            return false;
        }

        // ---------------------------------------------------------------- client: carrier

        private void ClientCarryUpdate()
        {
            var prop = CarryProp;
            var rb = Body;
            bool held = HeldBy(ENT_Player.GetPlayer());
            if (held && !prop.stuck)
            {
                if (_carry == Carry.None)
                {
                    CtLog.Info($"[Entities] carrying {name} {Id} (host keeps its AI; streaming the pose)");
                    _carryNext = 0f;
                }
                _carry = Carry.Holding;
            }
            else if (_carry == Carry.Holding)
            {
                _carry = Carry.Settling;
                _settleStart = Time.time;
                _still = 0f;
            }
            if (_carry == Carry.None) return;

            if (rb != null && rb.isKinematic && !prop.stuck) rb.isKinematic = false;
            bool final = false;
            if (_carry == Carry.Settling)
            {
                bool slow = rb == null || (rb.linearVelocity.sqrMagnitude < 0.04f && rb.angularVelocity.sqrMagnitude < 0.25f);
                _still = slow ? _still + Time.deltaTime : 0f;
                if (_still > 0.5f || Time.time - _settleStart > 6f) final = true;
            }
            if (final || Time.unscaledTime >= _carryNext)
            {
                _carryNext = Time.unscaledTime + SendInterval;
                SendCarry(final, held);
            }
            if (!final) return;
            _carry = Carry.None;
            if (rb != null) rb.isKinematic = true;   // puppet again: follow the host from here
            ClearSnapshots();
            _ignoreSnapsUntil = Time.time + 0.2f;
            CtLog.Info($"[Entities] carry {name} carry ended: settled at {DescribePose()} (sent {CarrySent})");
        }

        private void SendCarry(bool final, bool held)
        {
            var t = Entity.transform;
            ushort lvl = LevelSpace.LevelOf(t);
            Vector3 local;
            if (lvl == LevelSpace.NoLevel) lvl = LevelSpace.ToLocal(t.position, out local);
            else local = LevelSpace.ToLocal(lvl, t.position);
            Vector3 vel = Vector3.zero, ang = Vector3.zero;
            var rb = Body;
            if (rb != null && !rb.isKinematic) { vel = rb.linearVelocity; ang = rb.angularVelocity; }
            if (lvl != LevelSpace.NoLevel && LevelSpace.TryGetLevel(lvl, out var lt)) { vel = lt.InverseTransformDirection(vel); ang = lt.InverseTransformDirection(ang); }
            byte flags = 0;
            if (final) flags |= TurretCarryMsg.FlagFinal;
            if (held) flags |= TurretCarryMsg.FlagHeld;
            Net.Send(new TurretCarryMsg
            {
                Id = Id, Flags = flags, Level = lvl, LocalPos = local, LocalRot = LevelSpace.RotToLocal(lvl, t.rotation),
                LocalVel = vel, LocalAngVel = ang,
            }, Target.Host, final ? Delivery.Reliable : Delivery.Unreliable);
            CarrySent++;
        }

        // ---------------------------------------------------------------- host: follows the carrier

        internal static void OnCarryMsg(TurretCarryMsg m, MessageContext ctx)
        {
            if (!Net.IsHost || ctx.IsLocal) return;
            if (!Replicator.TryGet(m.Id, out var o) || !(o is EntityNet tn) || !tn.HasAuthority || tn.CarryProp == null)
            { CarryRejected++; return; }
            tn.OnCarry(m, ctx.Sender);
        }

        private void OnCarry(in TurretCarryMsg m, byte peer)
        {
            var sender = PlayerRegistry.Get(peer);
            if (sender == null || !sender.Alive) { CarryRejected++; return; }
            if (_driver != NetConst.InvalidPeer && _driver != peer && Time.time - _driveLast < DriverTimeout) { CarryRejected++; return; }
            if (HeldBy(ENT_Player.GetPlayer())) { CarryRejected++; return; }    // the host's own hand has it
            if (!LevelSpace.TryToWorld(m.Level, m.LocalPos, out var world)) { CarryRejected++; return; }
            if (Vector3.Distance(sender.Position, world) > MaxCarryReach || (_driver == NetConst.InvalidPeer && Vector3.Distance(sender.Position, transform.position) > MaxCarryReach))
            {
                CarryRejected++;
                CtLog.Debug($"[Entities] carry {name}: carry sample from #{peer} rejected (too far)");
                return;
            }
            if (_driver == NetConst.InvalidPeer)
            {
                var prop = CarryProp;
                if (prop.stuck) { using (Net.Suppress()) prop.Unstick(); }
                CtLog.Info($"[Entities] carry {name} {Id} carried by #{peer} (was at {DescribePose()})");
            }
            _driver = peer;
            _driveLast = Time.time;
            _dPos = world;
            _dRot = LevelSpace.RotToWorld(m.Level, m.LocalRot);
            Vector3 vel = m.LocalVel, ang = m.LocalAngVel;
            if (m.Level != LevelSpace.NoLevel && LevelSpace.TryGetLevel(m.Level, out var lt)) { vel = lt.TransformDirection(vel); ang = lt.TransformDirection(ang); }
            _dVel = vel; _dAngVel = ang;
            if ((m.Flags & TurretCarryMsg.FlagFinal) != 0) _driveFinal = true;
            CarryApplied++;
        }

        private void HostCarryUpdate()
        {
            if (_driver == NetConst.InvalidPeer) return;
            var rb = Body;
            var t = Entity.transform;
            if (!_driveFinal && Time.time - _driveLast > DriverTimeout)
            {
                CtLog.Info($"[Entities] carry {name}: carrier #{_driver} went silent, releasing");
                _driveFinal = true; _dVel = Vector3.zero; _dAngVel = Vector3.zero; _dPos = t.position; _dRot = t.rotation;
            }
            if (rb != null) rb.isKinematic = true;
            Vector3 pos; Quaternion rot;
            if (_driveFinal || (t.position - _dPos).sqrMagnitude > 9f) { pos = _dPos; rot = _dRot; }
            else
            {
                float k = 1f - Mathf.Exp(-20f * Time.deltaTime);
                pos = Vector3.Lerp(t.position, _dPos, k);
                rot = Quaternion.Slerp(t.rotation, _dRot, k);
            }
            if (rb != null) { rb.position = pos; rb.rotation = rot; }
            t.SetPositionAndRotation(pos, rot);
            if (!_driveFinal) return;

            byte was = _driver;
            _driver = NetConst.InvalidPeer;
            _driveFinal = false;
            if (rb != null)
            {
                rb.isKinematic = CarryProp.stuck;
                if (!rb.isKinematic) { rb.linearVelocity = _dVel; rb.angularVelocity = _dAngVel; }
            }
            CtLog.Info($"[Entities] carry {name} carry by #{was} ended at {DescribePose()} (samples {CarryApplied}, rejected {CarryRejected})");
        }

        // ---------------------------------------------------------------- debug

        internal string DescribePose()
        {
            if (Entity == null) return "?";
            ushort lvl = LevelSpace.ToLocal(Entity.transform.position, out var local);
            return $"lvl {lvl} local ({local.x:0.00},{local.y:0.00},{local.z:0.00}) up-angle {Vector3.Angle(Entity.transform.up, Vector3.up):0} {(Entity is DEN_Turret t ? " knocked " + TurretNet.IsKnockedOver(t) : "")}";
        }

        internal string DescribeCarry() =>
            $"carry={_carry} driver={(_driver == NetConst.InvalidPeer ? "-" : "#" + _driver)} sent={CarrySent} applied={CarryApplied} rejected={CarryRejected}";
    }
}
