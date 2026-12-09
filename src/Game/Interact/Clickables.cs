using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Interact
{
    public static class Clickables
    {
        internal static readonly AccessTools.FieldRef<CL_Button, bool> Cooldown = AccessTools.FieldRefAccess<CL_Button, bool>("cooldown");
        internal static readonly AccessTools.FieldRef<CL_Button, int> Presses = AccessTools.FieldRefAccess<CL_Button, int>("presses");

        private static readonly Dictionary<NetId, byte> _holders = new Dictionary<NetId, byte>();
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

        public static void Reset() { _holders.Clear(); _localLevers.Clear(); Levers.Reset(); }

        internal static bool IsHeld(NetId id) => _holders.ContainsKey(id) || _localLevers.ContainsKey(id);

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
                Levers.RemoteRelease(hb as CL_HoldLever);
                Net.Send(new HoldChange { Id = id, Start = false, Value = hb != null ? hb.curValue : 0f }, Target.Others);
            }
        }


        internal struct PressState { public bool Active; public bool Mirror; public NetId Id; public int PressesBefore; }

        internal static PressState BeforeButton(CL_Button b, byte impact = 0)
        {
            var st = default(PressState);
            if (!Net.Active || Net.Suppressed || !InteractScope.TryGetId(b, out var id)) return st;
            if (Computers.IsLocalOnly(b)) { Computers.LocalPresses++; return st; }
            st.Active = true; st.Id = id; st.PressesBefore = Presses(b);
            if (Net.IsClient)
            {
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
                if (Presses(b) != st.PressesBefore) InteractReplay.Counted(st.Id, b);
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
            if (InteractReplay.MustDefer(m.Id)) { InteractReplay.Defer(m.Id, "press", () => ApplyRelayedPress(m)); return; }
            ApplyRelayedPress(m);
        }

        internal static bool HostPress(NetId id, CL_Button b, byte sender, float range)
        {
            bool lift = b != null && Lifts.IsLiftButton(b);
            if (b == null || !(b.CanInteract() || (lift && !Cooldown(b))) || !InteractScope.InRange(sender, b.transform.position, range)) { Denied++; return false; }
            bool seal = Hatches.IsSeal(b);
            if (seal && !Hatches.HostMayPress(b, sender)) { Denied++; return false; }
            if (lift && !Lifts.HostMayPress(b, sender)) { Denied++; return false; }
            bool doorSwitch = DoorSwitches.IsGated(b);
            if (doorSwitch && !DoorSwitches.HostMayPress(b, sender)) { Denied++; return false; }
            seal |= lift || doorSwitch;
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


        internal static bool BeforeHoldStart(CL_HoldButton hb)
        {
            if (!Net.Active || Net.Suppressed || !InteractScope.TryGetId(hb, out var id) || Computers.IsLocalOnly(hb)) return false;
            if (Net.IsHost) _holders[id] = Net.LocalPeer;
            if (hb is CL_HoldLever lv) { _localLevers[id] = lv; Levers.LocalGrab(lv); Levers.Track(id, lv); }
            Net.Send(new HoldChange { Id = id, Start = true, Value = hb.curValue }, Net.IsHost ? Target.Others : Target.Host);
            return Net.IsClient;
        }

        internal static bool BeforeHoldStop(CL_HoldButton hb)
        {
            if (!Net.Active || Net.Suppressed || !InteractScope.TryGetId(hb, out var id) || Computers.IsLocalOnly(hb)) return false;
            if (Net.IsHost) _holders.Remove(id);
            if (_localLevers.Remove(id) && hb is CL_HoldLever lv)
            {
                if (Net.IsClient) Net.Send(new LeverAngle { Id = id, Angle = GameFields.HoldLeverAngle(lv) }, Target.Host);
                Levers.LocalRelease(lv);
            }
            Net.Send(new HoldChange { Id = id, Start = false, Value = hb.curValue }, Net.IsHost ? Target.Others : Target.Host);
            return Net.IsClient;
        }

        private static void OnHold(HoldChange m, MessageContext ctx)
        {
            if (ctx.IsLocal) return;
            var hb = InteractScope.Resolve<CL_HoldButton>(m.Id);
            if (hb == null || Computers.IsLocalOnly(hb)) return;
            if (float.IsNaN(m.Value) || float.IsInfinity(m.Value)) return;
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
                    if (hb is CL_HoldLever tracked) Levers.Track(m.Id, tracked);
                }
                else
                {
                    if (_holders.TryGetValue(m.Id, out var h) && h != ctx.Sender) return;
                    _holders.Remove(m.Id);
                }
                ApplyHold(hb, m.Start, m.Value);
                if (!m.Start) Levers.RemoteRelease(hb as CL_HoldLever);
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
            if (!Net.Active || (_localLevers.Count == 0 && Net.IsClient) || Time.time < _nextLever) return;
            _nextLever = Time.time + 0.1f;
            if (Net.IsHost) { Levers.TickHost(0.1f); return; }
            foreach (var kv in _localLevers)
            {
                if (kv.Value == null) continue;
                Net.Send(new LeverAngle { Id = kv.Key, Angle = GameFields.HoldLeverAngle(kv.Value) }, Net.IsHost ? Target.Others : Target.Host, Delivery.Unreliable);
            }
        }

        private static void OnLever(LeverAngle m, MessageContext ctx)
        {
            if (ctx.IsLocal || float.IsNaN(m.Angle) || float.IsInfinity(m.Angle)) return;
            if (Net.IsHost) { if (!_holders.TryGetValue(m.Id, out var h) || h != ctx.Sender) return; }
            else if (!ctx.FromHost) return;
            var lv = InteractScope.Resolve<CL_HoldLever>(m.Id);
            if (lv != null && !_localLevers.ContainsKey(m.Id)) Levers.SetRemote(lv, m.Angle);
        }

        public static string Describe() => $"buttons presses={Presses_} relayed={Relayed} denied={Denied} holders={_holders.Count} myLevers={_localLevers.Count} {Levers.Describe()}";
    }
}
