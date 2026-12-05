using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    /// <summary>
    /// Buttons, toggles, hold buttons and levers. The press is replicated (input), every peer runs the object's own
    /// UnityEvent chain; world-authoritative effects inside that chain only happen on the host (see InteractScope).
    /// <list type="bullet">
    /// <item>Host press: runs normally, then broadcast.</item>
    /// <item>Client press: runs locally as a mirror (local-player effects + visuals only), host validates (existence,
    /// distance, CanInteract), re-runs it authoritatively under Suppress and relays it to the other clients.</item>
    /// </list>
    /// Clickables that drive a player's own computer session are never replicated (<see cref="Computers"/>).
    /// </summary>
    public static class Clickables
    {
        internal static readonly AccessTools.FieldRef<CL_Button, bool> Cooldown = AccessTools.FieldRefAccess<CL_Button, bool>("cooldown");
        internal static readonly AccessTools.FieldRef<CL_Button, int> Presses = AccessTools.FieldRefAccess<CL_Button, int>("presses");
        internal static readonly AccessTools.FieldRef<CL_HoldLever, float> CurrentAngle = AccessTools.FieldRefAccess<CL_HoldLever, float>("currentAngle");

        /// <summary>Host: hold button id → holding peer.</summary>
        private static readonly Dictionary<NetId, byte> _holders = new Dictionary<NetId, byte>();
        /// <summary>Levers held by the local player (angle is streamed).</summary>
        private static readonly Dictionary<NetId, CL_HoldLever> _localLevers = new Dictionary<NetId, CL_HoldLever>();
        private static float _nextLever;

        public static int Presses_, Relayed, Denied;

        public static void Init()
        {
            Net.On<ButtonPress>(OnPress);
            Net.On<HoldChange>(OnHold);
            Net.On<HoldDenied>(OnHoldDenied);
            Net.On<LeverAngle>(OnLever);
        }

        public static void Reset() { _holders.Clear(); _localLevers.Clear(); }

        /// <summary>Host: somebody holds this hold button / lever right now. Client: the local player holds this lever.</summary>
        internal static bool IsHeld(NetId id) => _holders.ContainsKey(id) || _localLevers.ContainsKey(id);

        /// <summary>Host: who holds this hold button / lever (DoorSwitches).</summary>
        internal static bool HolderOf(NetId id, out byte peer) => _holders.TryGetValue(id, out peer);

        public static void OnPeerLeft(byte peer)
        {
            if (!Net.IsHost) return;
            var rm = new List<NetId>();
            foreach (var kv in _holders) if (kv.Value == peer) rm.Add(kv.Key);
            foreach (var id in rm)
            {
                _holders.Remove(id);
                var hb = InteractScope.Resolve<CL_HoldButton>(id);
                if (hb != null) ApplyHold(hb, false, hb.curValue);
                Net.Send(new HoldChange { Id = id, Start = false, Value = hb != null ? hb.curValue : 0f }, Target.Others);
            }
        }

        // ---------------- buttons ----------------

        internal struct PressState { public bool Active; public bool Mirror; public NetId Id; public int PressesBefore; }

        /// <param name="impact">Non-zero for a press by a hit (projectile / hammer / grapple, <see cref="ImpactPresses"/>):
        /// a client asks with <see cref="ImpactPressMsg"/> (hit ranges) instead of <see cref="ButtonPress"/>.</param>
        internal static PressState BeforeButton(CL_Button b, byte impact = 0)
        {
            var st = default(PressState);
            if (!Net.Active || Net.Suppressed || !InteractScope.TryGetId(b, out var id)) return st;
            if (Computers.IsLocalOnly(b)) { Computers.LocalPresses++; return st; }   // per-player computer: local only
            st.Active = true; st.Id = id; st.PressesBefore = Presses(b);
            if (Net.IsClient)
            {
                // ask the host first (the request is ordered before anything the mirrored chain might send)
                if (impact != 0) Net.Send(new ImpactPressMsg { Id = id, Kind = impact }, Target.Host);
                else Net.Send(new ButtonPress { Id = id }, Target.Host);
                InteractScope.EnterMirror();
                st.Mirror = true;
            }
            return st;
        }

        internal static void AfterButton(CL_Button b, PressState st)
        {
            if (!st.Active) return;
            if (st.Mirror)
            {
                InteractScope.ExitMirror(); Presses_++;
                if (Presses(b) != st.PressesBefore) InteractReplay.Counted(st.Id, b);   // the host runs and counts it too
                return;
            }
            if (Net.IsHost && Presses(b) != st.PressesBefore)
            {
                Presses_++;
                Net.Send(Make(st.Id, b), Target.Others);
                InteractReplay.Counted(st.Id, b);
            }
        }

        private static ButtonPress Make(NetId id, CL_Button b)
        {
            var m = new ButtonPress { Id = id };
            if (b is CL_ToggleButton t) { m.HasToggle = true; m.State = t.state; }
            return m;
        }

        private static void OnPress(ButtonPress m, MessageContext ctx)
        {
            if (ctx.IsLocal) return;
            var b = InteractScope.Resolve<CL_Button>(m.Id);
            if (b != null && Computers.IsLocalOnly(b)) return;
            if (Net.IsHost) { HostPress(m.Id, b, ctx.Sender, 10f); return; }
            if (!ctx.FromHost) return;
            // the level is not here yet (still loading) or not settled: hold the press and run it in arrival order once it
            // is (InteractReplay); presses missed entirely (joined later) come back from the host's press count
            if (InteractReplay.MustDefer(m.Id)) { InteractReplay.Defer(m.Id, "press", () => ApplyRelayedPress(m)); return; }
            ApplyRelayedPress(m);
        }

        /// <summary>
        /// Host: run a client's press (a click within <paramref name="range"/> m, or a hit, see <see cref="ImpactPresses"/>)
        /// and relay it. True when it ran.
        /// </summary>
        internal static bool HostPress(NetId id, CL_Button b, byte sender, float range)
        {
            // lift start buttons are only "interactable" for the player standing in the cabin on each machine
            // (vanilla zone trigger): the host checks the cabin itself instead (Lifts)
            bool lift = b != null && Lifts.IsLiftButton(b);
            if (b == null || !(b.CanInteract() || (lift && !Cooldown(b))) || !InteractScope.InRange(sender, b.transform.position, range)) { Denied++; return false; }
            // seal buttons (Hatches): only once every living player is past the hatch; the presser did not mirror it
            bool seal = Hatches.IsSeal(b);
            if (seal && !Hatches.HostMayPress(b, sender)) { Denied++; return false; }
            if (lift && !Lifts.HostMayPress(b, sender)) { Denied++; return false; }
            bool doorSwitch = DoorSwitches.IsGated(b);   // closes a door: everybody out of the doorway (DoorSwitches)
            if (doorSwitch && !DoorSwitches.HostMayPress(b, sender)) { Denied++; return false; }
            seal |= lift || doorSwitch;   // not mirrored by the presser either: relay to everybody
            int before = Presses(b);
            using (InteractScope.Apply())
            {
                try { b.Interact(); } catch (Exception e) { CtLog.Warn("[Buttons] host press: " + e.Message); }
            }
            if (Presses(b) == before) { Denied++; return false; }
            Relayed++;
            Net.Send(Make(id, b), seal ? Target.Others : Target.AllExcept(sender));
            InteractReplay.Counted(id, b);
            return true;
        }

        /// <summary>Client: run a press the host relayed (directly, or held until its level was ready).</summary>
        private static void ApplyRelayedPress(ButtonPress m)
        {
            var b = InteractScope.Resolve<CL_Button>(m.Id);
            if (b == null || Computers.IsLocalOnly(b)) return;
            int pressesBefore = Presses(b);
            using (InteractScope.Apply())
            {
                try
                {
                    Cooldown(b) = false;
                    if (m.HasToggle && b is CL_ToggleButton t)
                    {
                        b.Interact();
                        if (t.state != m.State) t.SetStateWithoutEvent(m.State);
                    }
                    else b.Interact();
                }
                catch (Exception e) { CtLog.Warn("[Buttons] remote press: " + e.Message); }
            }
            if (Presses(b) != pressesBefore) InteractReplay.Counted(m.Id, b);
        }

        // ---------------- hold buttons / levers ----------------

        internal static bool BeforeHoldStart(CL_HoldButton hb)
        {
            if (!Net.Active || Net.Suppressed || !InteractScope.TryGetId(hb, out var id) || Computers.IsLocalOnly(hb)) return false;
            if (Net.IsHost) _holders[id] = Net.LocalPeer;   // the host's own grab already happened locally
            if (hb is CL_HoldLever lv) _localLevers[id] = lv;
            Net.Send(new HoldChange { Id = id, Start = true, Value = hb.curValue }, Net.IsHost ? Target.Others : Target.Host);
            return Net.IsClient;   // client: mirror the chain
        }

        internal static bool BeforeHoldStop(CL_HoldButton hb)
        {
            if (!Net.Active || Net.Suppressed || !InteractScope.TryGetId(hb, out var id) || Computers.IsLocalOnly(hb)) return false;
            if (Net.IsHost) _holders.Remove(id);
            _localLevers.Remove(id);
            Net.Send(new HoldChange { Id = id, Start = false, Value = hb.curValue }, Net.IsHost ? Target.Others : Target.Host);
            return Net.IsClient;
        }

        private static void OnHold(HoldChange m, MessageContext ctx)
        {
            if (ctx.IsLocal) return;
            var hb = InteractScope.Resolve<CL_HoldButton>(m.Id);
            if (hb == null || Computers.IsLocalOnly(hb)) return;
            if (Net.IsHost)
            {
                if (m.Start)
                {
                    if (!InteractScope.InRange(ctx.Sender, hb.transform.position, 10f)) return;
                    if (_holders.TryGetValue(m.Id, out var other) && other != ctx.Sender && !hb.canTwoHand)
                    {
                        Denied++;
                        Net.Send(new HoldDenied { Id = m.Id }, Target.ToPeer(ctx.Sender));
                        return;
                    }
                    _holders[m.Id] = ctx.Sender;
                }
                else
                {
                    if (_holders.TryGetValue(m.Id, out var h) && h != ctx.Sender) return;
                    _holders.Remove(m.Id);
                }
                ApplyHold(hb, m.Start, m.Value);
                Net.Send(m, Target.AllExcept(ctx.Sender));
                return;
            }
            if (!ctx.FromHost) return;
            ApplyHold(hb, m.Start, m.Value);
        }

        private static void ApplyHold(CL_HoldButton hb, bool start, float value)
        {
            using (InteractScope.Apply())
            {
                try
                {
                    hb.curValue = value;
                    if (start) hb.Interact();
                    else hb.StopInteract(null, null, "");
                }
                catch (Exception e) { CtLog.Warn("[Buttons] hold apply: " + e.Message); }
            }
        }

        private static void OnHoldDenied(HoldDenied m, MessageContext ctx)
        {
            if (!ctx.FromHost) return;
            var hb = InteractScope.Resolve<CL_HoldButton>(m.Id);
            _localLevers.Remove(m.Id);
            if (hb != null) using (InteractScope.Apply()) hb.DropAllHands();
        }

        internal static void TickLevers()
        {
            if (!Net.Active || _localLevers.Count == 0 || Time.time < _nextLever) return;
            _nextLever = Time.time + 0.1f;
            foreach (var kv in _localLevers)
            {
                if (kv.Value == null) continue;
                Net.Send(new LeverAngle { Id = kv.Key, Angle = CurrentAngle(kv.Value) }, Net.IsHost ? Target.Others : Target.Host, Delivery.Unreliable);
            }
        }

        private static void OnLever(LeverAngle m, MessageContext ctx)
        {
            if (ctx.IsLocal || float.IsNaN(m.Angle) || float.IsInfinity(m.Angle)) return;
            if (Net.IsHost)
            {
                if (!_holders.TryGetValue(m.Id, out var h) || h != ctx.Sender) return;
                Net.Send(m, Target.AllExcept(ctx.Sender), Delivery.Unreliable);
            }
            else if (!ctx.FromHost) return;
            var lv = InteractScope.Resolve<CL_HoldLever>(m.Id);
            if (lv != null && !_localLevers.ContainsKey(m.Id)) using (InteractScope.Apply()) lv.ForceAngle(m.Angle);
        }

        public static string Describe() => $"buttons presses={Presses_} relayed={Relayed} denied={Denied} holders={_holders.Count} myLevers={_localLevers.Count}";
    }
}
