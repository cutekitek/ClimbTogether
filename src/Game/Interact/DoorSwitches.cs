using System;
using System.Collections.Generic;
using System.Text;
using ClimbTogether.Networking;
using ClimbTogether.UI;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Events;

namespace ClimbTogether.Game.Interact
{
    /// <summary>
    /// Switches that close doors (play test: "All triggers linked to switches that close doors need to be synchronized.
    /// These switches should only be toggleable once all players have cleared the doorway area").
    /// <para>A <b>door switch</b> is a static CL_Button / CL_ToggleButton whose press chain, or a static CL_HoldLever whose
    /// snap point (onEntered) or angle output, closes a door-sized UT_Door, door-like animator bool or "close" animator
    /// trigger (<see cref="DoorSwitchTargets"/>, geometry <see cref="DoorwayGeometry"/>). Seal buttons (Hatches), lift
    /// buttons (Lifts), per-player computer buttons and entity parts keep their own handling.</para>
    /// <list type="bullet">
    /// <item><b>One run, on the host.</b> Clients never mirror a door-switch button (click or hit): they ask the host,
    /// which runs it and relays it to everybody (presser included, like seal and lift buttons), so the toggle state, the
    /// timers and the whole chain run once per machine from the host's decision. Door states stay host world state
    /// (Door / Hatch kinds), presses are counted (ButtonPresses) for joiners and peers that were loading.</item>
    /// <item><b>Gate.</b> A press that would close at least one open door is refused until every living player has
    /// cleared that door's doorway and nobody is on the far side of it from the presser (<see cref="DoorwayRule"/>). The
    /// presser sees why. Presses that open or close nothing are never gated.</item>
    /// <item><b>Levers.</b> The host evaluates the same rule for the lever's holder and sends a permit; while not
    /// permitted, every machine keeps the lever out of its closing snap points (and keeps an angle-output lever from
    /// turning further in the closing direction), and the holder gets the refusal text.</item>
    /// <item><b>Timers a switch starts.</b> A close that comes after a timer / delayed group of an accepted press is held
    /// by the host while a living player stands in that doorway, and runs as soon as it is clear.</item>
    /// </list>
    /// </summary>
    public static class DoorSwitches
    {
        internal sealed class Switch
        {
            public NetId Id;
            public ushort Level;
            public Component Source;                         // CL_Button or CL_HoldLever
            public string Path;
            public List<CloseTarget> Press = new List<CloseTarget>(), On = new List<CloseTarget>(), Off = new List<CloseTarget>();
            public Dictionary<int, List<CloseTarget>> Snaps = new Dictionary<int, List<CloseTarget>>();
            public List<CloseTarget> AngleOut = new List<CloseTarget>();
            // lever gate
            public bool Permit;                              // host: computed; client: last host value (default: not permitted)
            public string Text = "";
            public float HoldAngle = float.NaN;
            public float NextSend, LastToast;
            public bool Sent;
            public int ActiveSnaps;                          // host: snap points active at the last tick (bit per index)
            public string Name => Source != null ? Source.name : "?";
            public bool IsLever => Source is CL_HoldLever;

            public IEnumerable<CloseTarget> All()
            {
                foreach (var t in Press) yield return t;
                foreach (var t in On) yield return t;
                foreach (var t in Off) yield return t;
                foreach (var kv in Snaps) foreach (var t in kv.Value) yield return t;
                foreach (var t in AngleOut) yield return t;
            }
        }

        private static readonly Dictionary<int, Switch> _byInstance = new Dictionary<int, Switch>();
        private static readonly Dictionary<NetId, Switch> _byId = new Dictionary<NetId, Switch>();

        /// <summary>Host: doors whose close is guarded after an accepted press (timer chains): door instance → (target, until).</summary>
        private static readonly Dictionary<int, (CloseTarget t, float until, string sw)> _guards = new Dictionary<int, (CloseTarget, float, string)>();
        /// <summary>Host: guarded closes held while somebody is in the doorway.</summary>
        private static readonly Dictionary<int, (CloseTarget t, string arg, float since, string sw)> _held = new Dictionary<int, (CloseTarget, string, float, string)>();
        [ThreadStatic] private static int _releasing;
        private static float _nextTick;

        public static int Accepted, Refused, Requests, LeverClamps, ClosesHeld, ClosesReleased, PermitsSent;
        public static string Last = "";

        internal static int Count => _byId.Count;
        public static bool IsGated(CL_Button b) => b != null && Net.Active && _byInstance.ContainsKey(b.GetInstanceID());

        public static void Init()
        {
            Net.On<DoorWaitMsg>(OnWait);
            Net.On<LeverPermitMsg>(OnPermit);
            StaticIds.LevelIndexed += OnLevelIndexed;
            StaticIds.LevelForgotten += OnLevelForgotten;
        }

        public static void Reset() { _byInstance.Clear(); _byId.Clear(); _guards.Clear(); _held.Clear(); }

        // ======================= index =======================

        internal static void OnLevelIndexed(ushort level, Transform root)
        {
            if (!Net.Active || root == null) return;
            int n = 0;
            try
            {
                foreach (var b in root.GetComponentsInChildren<CL_Button>(true))
                {
                    if (b == null || !Eligible(b, out var id)) continue;
                    if (Hatches.IsSeal(b) || Lifts.IsLiftButton(b)) continue;   // their own gates
                    var s = new Switch { Id = id, Level = level, Source = b, Path = PathOf(b.transform, root) };
                    s.Press = Doorish(DoorSwitchTargets.Collect(b.activeEvent));
                    if (b is CL_ToggleButton tb) { s.On = Doorish(DoorSwitchTargets.Collect(tb.onEvent)); s.Off = Doorish(DoorSwitchTargets.Collect(tb.offEvent)); }
                    if (s.Press.Count + s.On.Count + s.Off.Count == 0) continue;
                    Add(s); n++;
                }
                foreach (var lv in root.GetComponentsInChildren<CL_HoldLever>(true))
                {
                    if (lv == null || !Eligible(lv, out var id)) continue;
                    var s = new Switch { Id = id, Level = level, Source = lv, Path = PathOf(lv.transform, root) };
                    if (lv.snapPoints != null)
                        for (int i = 0; i < lv.snapPoints.Length; i++)
                        {
                            var sp = lv.snapPoints[i];
                            if (sp == null) continue;
                            var ts = Doorish(DoorSwitchTargets.Collect(sp.onEntered));
                            if (ts.Count > 0) s.Snaps[i] = ts;
                        }
                    s.AngleOut = Doorish(DoorSwitchTargets.Collect(lv.angleOutput));
                    if (s.Snaps.Count == 0 && s.AngleOut.Count == 0) continue;
                    Add(s); n++;
                }
            }
            catch (Exception e) { CtLog.Error("[DoorSwitch] index", e); }
            if (n > 0)
                foreach (var s in _byId.Values)
                    if (s.Level == level)
                        CtLog.Info($"[DoorSwitch] level {level}: door switch '{s.Path}' {s.Id} ({Kind(s)}) closes {Targets(s)}");
        }

        private static bool Eligible(Component c, out NetId id)
        {
            id = NetId.None;
            if (!StaticIds.TryGet(c.transform, out id) || !id.IsStatic) return false;
            if (Computers.IsLocalOnly(c) || c.GetComponentInParent<GameEntity>() != null) return false;
            return true;
        }

        /// <summary>Only door-sized targets: a switch's own handle animated by a UT_Door is not a doorway.</summary>
        private static List<CloseTarget> Doorish(List<CloseTarget> l)
        {
            l.RemoveAll(t => !DoorwayGeometry.DoorSized(t.Door, out _));
            return l;
        }

        private static void Add(Switch s)
        {
            _byInstance[s.Source.GetInstanceID()] = s;
            _byId[s.Id] = s;
        }

        internal static void OnLevelForgotten(ushort level)
        {
            ushort key = NetId.LevelInstanceKey(level);
            List<NetId> rm = null;
            foreach (var id in _byId.Keys) if (id.LevelInstance == key) (rm ?? (rm = new List<NetId>())).Add(id);
            if (rm != null)
                foreach (var id in rm)
                {
                    var s = _byId[id];
                    _byId.Remove(id);
                    if (s.Source != null) _byInstance.Remove(s.Source.GetInstanceID());
                }
        }

        /// <summary>Scene load: the levels indexed before it (level tester) get their switches back.</summary>
        internal static void Reindex()
        {
            Reset();
            if (!Net.Active) return;
            foreach (var kv in LevelSpace.Levels)
                if (kv.Value != null && StaticIds.IsIndexed(kv.Key)) OnLevelIndexed(kv.Key, kv.Value);
        }

        internal static string Kind(Switch s) =>
            s.Source is CL_ToggleButton ? "toggle button" : s.Source is CL_Button ? "button" : s.Snaps.Count > 0 ? "lever snap" : "lever angle";

        internal static string Targets(Switch s)
        {
            var parts = new List<string>();
            if (s.Press.Count > 0) parts.Add("press: " + Join(s.Press));
            if (s.On.Count > 0) parts.Add("on: " + Join(s.On));
            if (s.Off.Count > 0) parts.Add("off: " + Join(s.Off));
            foreach (var kv in s.Snaps) parts.Add($"snap {kv.Key}: " + Join(kv.Value));
            if (s.AngleOut.Count > 0) parts.Add("angle: " + Join(s.AngleOut));
            return string.Join(" | ", parts);
        }

        internal static string Join(List<CloseTarget> l)
        {
            var sb = new StringBuilder();
            foreach (var t in l) { if (sb.Length > 0) sb.Append(", "); sb.Append(t.Describe()); }
            return sb.ToString();
        }

        private static string PathOf(Transform t, Transform root)
        {
            var parts = new List<string>();
            for (var x = t; x != null && x != root; x = x.parent) parts.Add(x.name);
            parts.Reverse();
            return string.Join("/", parts);
        }

        // ======================= the rule =======================

        /// <summary>The targets a press of this button fires now (a toggle fires on / off by its new state, then activeEvent).</summary>
        private static List<CloseTarget> PressTargets(Switch s)
        {
            var l = new List<CloseTarget>(s.Press);
            if (s.Source is CL_ToggleButton tb) l.AddRange(tb.state ? s.Off : s.On);   // the press flips the state first
            return l;
        }

        internal struct Verdict
        {
            public string Text;                       // null = may close
            public int Closing;                       // targets that would close now
            public List<string> InDoorway, FarSide;
            public string Detail;
        }

        /// <summary>
        /// Host: may <paramref name="presser"/> fire these targets now? Only targets that would close something count;
        /// each one's doorway is checked against every player (<see cref="DoorwayRule"/>).
        /// </summary>
        internal static Verdict Evaluate(IEnumerable<CloseTarget> targets, byte presser, Vector3? switchPos, bool doorwayOnly = false)
        {
            var v = new Verdict { InDoorway = new List<string>(), FarSide = new List<string>() };
            var detail = new StringBuilder();
            var players = Players(out var names);
            var pp = PlayerRegistry.Get(presser);
            Vec3? presserPos = pp != null && (pp.IsLocal || pp.TargetObject != null) ? DoorwayGeometry.V(pp.Position) : (Vec3?)null;
            Vec3? sw = switchPos.HasValue ? DoorwayGeometry.V(switchPos.Value) : (Vec3?)null;
            foreach (var t in targets)
            {
                if (t?.Door == null || !DoorSwitchTargets.WouldClose(t)) continue;
                if (!DoorwayGeometry.TryGet(t.Door, out var d)) continue;
                v.Closing++;
                var blockers = doorwayOnly
                    ? DoorwayRule.Blockers(d, players, null, null)
                    : DoorwayRule.Blockers(d, players, presserPos, sw);
                if (doorwayOnly) blockers.RemoveAll(b => b.Value != DoorwayBlock.InDoorway);
                detail.Append($"{t.Door.name}: {d} presserSide={(doorwayOnly ? 0 : DoorwayRule.PresserSide(d, presserPos, sw))}");
                foreach (var p in players)   // where each player is, for the log (side -1/0/+1 of the door plane)
                    detail.Append($" [{(names.TryGetValue(p.Peer, out var pn) ? pn : "#" + p.Peer)}@({p.Pos.X:0.0},{p.Pos.Y:0.0},{p.Pos.Z:0.0}) side={DoorwayRule.SideOf(d, p.Pos)}{(p.Alive ? "" : " dead")}{(p.Known ? "" : " unknown")}]");
                foreach (var b in blockers)
                {
                    string n = b.Key == presser && !doorwayOnly ? "you" : names.TryGetValue(b.Key, out var nm) ? nm : "#" + b.Key;
                    var list = b.Value == DoorwayBlock.InDoorway ? v.InDoorway : v.FarSide;
                    if (!list.Contains(n)) list.Add(n);
                    detail.Append($" {n}:{b.Value}");
                }
                detail.Append("; ");
            }
            v.FarSide.RemoveAll(n => v.InDoorway.Contains(n));
            if (v.InDoorway.Count + v.FarSide.Count > 0) v.Text = DoorwayRule.WaitText(v.InDoorway, v.FarSide);
            v.Detail = detail.ToString();
            return v;
        }

        private static List<DoorwayPlayer> Players(out Dictionary<byte, string> names)
        {
            var list = new List<DoorwayPlayer>();
            names = new Dictionary<byte, string>();
            foreach (var p in PlayerRegistry.All)
            {
                if (p == null) continue;
                names[p.Peer] = p.Name;
                bool known = (p.IsLocal || p.TargetObject != null) && !Areas.IsAway(p);
                list.Add(new DoorwayPlayer(p.Peer, p.Alive, known, DoorwayGeometry.V(p.Position)));
            }
            return list;
        }

        // ======================= buttons =======================

        /// <summary>CL_Button.Interact(info) prefix and the host's own hit (ImpactPresses), after Hatches / Lifts. True = run vanilla.</summary>
        internal static bool BeforePress(CL_Button b)
        {
            if (!Net.Active || b == null || !_byInstance.TryGetValue(b.GetInstanceID(), out var s)) return true;
            if (Net.Suppressed) return true;   // host-accepted press relayed here / catch-up
            if (Net.IsClient)
            {
                // never mirrored: the host decides and relays the press to everybody (presser included)
                Requests++;
                Net.Send(new ButtonPress { Id = s.Id }, Target.Host);
                Note($"'{s.Name}' {s.Id}: press sent to the host (door switch, not mirrored)");
                return false;
            }
            return Decide(s, b, Net.LocalPeer);
        }

        /// <summary>Host, Clickables.HostPress for a client's press (click or hit). False = refused (the presser is told).</summary>
        internal static bool HostMayPress(CL_Button b, byte sender)
        {
            if (b == null || !_byInstance.TryGetValue(b.GetInstanceID(), out var s)) return true;
            return Decide(s, b, sender);
        }

        private static bool Decide(Switch s, CL_Button b, byte presser)
        {
            var targets = PressTargets(s);
            var v = Evaluate(targets, presser, b.transform.position);
            if (v.Text != null)
            {
                Refused++;
                Note($"'{s.Name}' {s.Id} pressed by #{presser} refused: {v.Text} [{v.Detail}]");
                Tell(presser, v.Text);
                return false;
            }
            Accepted++;
            Note($"'{s.Name}' {s.Id} pressed by #{presser}: {(v.Closing == 0 ? "closes nothing now (opens / no-op), not gated" : $"every doorway clear ({v.Closing} door(s) closing)")}, run on the host for everyone [{v.Detail}]");
            ArmGuards(s, targets);
            return true;
        }

        private static void Tell(byte peer, string text)
        {
            if (peer == Net.LocalPeer) Show(text);
            else Net.Send(new DoorWaitMsg { Text = text }, Target.ToPeer(peer));
        }

        private static void Show(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            try { Toasts.Show(text, ToastKind.Alert); } catch { }
            try { CL_UIManager.instance?.tipHeader?.ShowText(text); } catch { }
        }

        private static void OnWait(DoorWaitMsg m, MessageContext ctx)
        {
            if (!ctx.FromHost || string.IsNullOrEmpty(m.Text)) return;
            Note("host says: " + m.Text);
            Show(m.Text);
        }

        private static void Note(string s)
        {
            Last = s;
            CtLog.Info("[DoorSwitch] " + s);
        }

        // ======================= delayed closes (timers a switch starts) =======================

        private static void ArmGuards(Switch s, List<CloseTarget> targets)
        {
            foreach (var t in targets)
            {
                if (!t.Delayed || t.Door == null) continue;
                float until = Time.time + Mathf.Max(10f, t.DelaySeconds + 5f);
                _guards[t.Door.GetInstanceID()] = (t, until, s.Name);
                Note($"'{s.Name}': delayed close of '{t.Door.name}' ({t.Call}) guarded for {until - Time.time:0} s");
            }
        }

        /// <summary>
        /// Host, UT_Door.Close / closing SetAnimatorBool prefix: hold a guarded (timer-delayed) close while somebody stands
        /// in the doorway. True = held (skip vanilla now; it runs once the doorway is clear).
        /// </summary>
        internal static bool HoldClose(Component door, string arg)
        {
            if (!Net.IsHost || _releasing > 0 || door == null || _guards.Count == 0) return false;
            int key = door.GetInstanceID();
            if (!_guards.TryGetValue(key, out var g)) return false;
            if (Time.time > g.until) { _guards.Remove(key); return false; }
            if (door is UT_Door d && !d.IsOpen()) return false;
            var v = Evaluate(new[] { g.t }, Net.LocalPeer, null, doorwayOnly: true);
            float armedFor = Time.time - (g.until - Mathf.Max(10f, g.t.DelaySeconds + 5f));
            if (v.Text == null) { Note($"delayed close of '{door.name}' (from '{g.sw}') came {armedFor:0.0} s after the switch: doorway clear, runs"); return false; }
            if (!_held.ContainsKey(key))
            {
                ClosesHeld++;
                _held[key] = (g.t, arg, Time.time, g.sw);
                string text = "The door stays open — " + string.Join(", ", v.InDoorway) + (v.InDoorway.Count == 1 ? " is" : " are") + " still in the doorway";
                Note($"delayed close of '{door.name}' (from '{g.sw}') held: {text} [{v.Detail}]");
                Show(text);
                Net.Send(new DoorWaitMsg { Text = text }, Target.Others);
            }
            return true;
        }

        internal static void TickHost()
        {
            if (!Net.IsHost || Time.time < _nextTick) return;
            _nextTick = Time.time + 0.2f;
            if (_held.Count > 0)
            {
                List<int> done = null;
                foreach (var kv in _held)
                {
                    var t = kv.Value.t;
                    if (t.Door == null) { (done ?? (done = new List<int>())).Add(kv.Key); continue; }
                    var v = Evaluate(new[] { t }, Net.LocalPeer, null, doorwayOnly: true);
                    if (v.Text != null) continue;
                    (done ?? (done = new List<int>())).Add(kv.Key);
                    _releasing++;
                    try
                    {
                        if (t.Door is UT_Door d) d.Close();
                        else if (t.Door is UT_SimpleAnimatorController sac && kv.Value.arg != null) sac.SetAnimatorBool(kv.Value.arg);
                        ClosesReleased++;
                        Note($"doorway of '{t.Door.name}' clear: held close run now ({Time.time - kv.Value.since:0.0} s late)");
                    }
                    catch (Exception e) { CtLog.Warn("[DoorSwitch] release: " + e.Message); }
                    finally { _releasing--; }
                }
                if (done != null) foreach (var k in done) { _held.Remove(k); _guards.Remove(k); }
            }
            TickLeverPermits();
        }

        // ======================= levers =======================

        private static void TickLeverPermits()
        {
            foreach (var s in _byId.Values)
            {
                if (!s.IsLever || !(s.Source is CL_HoldLever lv) || lv == null || !lv.isActiveAndEnabled) continue;
                if (!AnyoneNear(lv.transform.position, 40f)) continue;
                // the side to keep is the holder's; with nobody on it, the lever's own side (not a past holder's,
                // who may have walked through since)
                byte holder = Clickables.HolderOf(s.Id, out var h) ? h : (byte)255;
                var targets = new List<CloseTarget>(s.AngleOut);
                foreach (var kv in s.Snaps)
                    if (lv.snapPoints != null && kv.Key < lv.snapPoints.Length && !lv.snapPoints[kv.Key].isActive) targets.AddRange(kv.Value);
                var v = Evaluate(targets, holder, lv.transform.position);
                bool permit = v.Text == null;
                bool changed = permit != s.Permit || (v.Text ?? "") != s.Text;
                if (changed)
                    Note($"lever '{s.Name}' {s.Id} (holder #{(holder == 255 ? "-" : holder.ToString())}): {(permit ? "may close" : "held back: " + v.Text)} [{v.Detail}]");
                s.Permit = permit; s.Text = v.Text ?? "";
                // a closing snap the lever just entered (with the host's permit): guard its delayed closes like a press
                int active = 0;
                if (lv.snapPoints != null)
                    for (int i = 0; i < lv.snapPoints.Length && i < 31; i++) if (lv.snapPoints[i] != null && lv.snapPoints[i].isActive) active |= 1 << i;
                foreach (var kv in s.Snaps)
                    if (kv.Key < 31 && (active & (1 << kv.Key)) != 0 && (s.ActiveSnaps & (1 << kv.Key)) == 0)
                    {
                        Accepted++;
                        Note($"lever '{s.Name}' {s.Id} entered closing snap {kv.Key} (holder #{(holder == 255 ? "-" : holder.ToString())}): {Join(kv.Value)}");
                        ArmGuards(s, kv.Value);
                    }
                s.ActiveSnaps = active;
                if (changed || !s.Sent || Time.time >= s.NextSend)
                {
                    s.Sent = true; s.NextSend = Time.time + 3f; PermitsSent++;
                    Net.Send(new LeverPermitMsg { Id = s.Id, Allowed = permit, Text = s.Text }, Target.Others);
                }
            }
        }

        private static bool AnyoneNear(Vector3 pos, float r)
        {
            foreach (var p in PlayerRegistry.All)
                if (p != null && p.Alive && (p.IsLocal || p.TargetObject != null) && (p.Position - pos).sqrMagnitude <= r * r) return true;
            return false;
        }

        private static void OnPermit(LeverPermitMsg m, MessageContext ctx)
        {
            if (Net.IsHost || !ctx.FromHost || !_byId.TryGetValue(m.Id, out var s)) return;
            if (s.Permit != m.Allowed) Note($"lever '{s.Name}' {s.Id}: host {(m.Allowed ? "permits closing" : "holds it back: " + m.Text)}");
            s.Permit = m.Allowed; s.Text = m.Text ?? "";
        }

        private static readonly AccessTools.FieldRef<CL_HoldLever, float> CurAngle = AccessTools.FieldRefAccess<CL_HoldLever, float>("currentAngle");
        private static readonly AccessTools.FieldRef<CL_HoldLever, float> TargetAngle = AccessTools.FieldRefAccess<CL_HoldLever, float>("targetAngle");
        private static readonly AccessTools.FieldRef<CL_HoldLever, float> LastAngle = AccessTools.FieldRefAccess<CL_HoldLever, float>("lastAngle");
        public const float SnapGuard = 1.5f;

        /// <summary>CL_HoldLever.ResolveSnapping prefix (every machine): keep a lever that may not close out of its closing
        /// snap points and from turning its angle output further shut.</summary>
        internal static void BeforeSnapping(CL_HoldLever lv)
        {
            if (!Net.Active || lv == null || !_byInstance.TryGetValue(lv.GetInstanceID(), out var s)) return;
            if (s.Permit) { s.HoldAngle = float.NaN; return; }
            bool clamped = false;
            float cur = CurAngle(lv), tgt = TargetAngle(lv);
            if (lv.snapPoints != null)
                foreach (var kv in s.Snaps)
                {
                    if (kv.Key >= lv.snapPoints.Length) continue;
                    var sp = lv.snapPoints[kv.Key];
                    if (sp == null || sp.isActive) continue;
                    float range = sp.snapRange + SnapGuard;
                    float side = Mathf.Sign(cur - sp.angle);
                    if (Mathf.Abs(cur - sp.angle) < 0.01f) side = Mathf.Sign(LastAngle(lv) - sp.angle);
                    if (side == 0f) side = 1f;
                    if (Mathf.Abs(cur - sp.angle) < range) { cur = sp.angle + side * range; clamped = true; }
                    if ((tgt - sp.angle) * side < range) { tgt = sp.angle + side * range; clamped = true; }
                }
            if (s.AngleOut.Count > 0)
            {
                if (float.IsNaN(s.HoldAngle)) s.HoldAngle = cur;
                float dir = lv.angleOutputHigh >= lv.angleOutputLow ? -1f : 1f;   // the angle direction that lowers the output
                if ((cur - s.HoldAngle) * dir > 0.01f) { cur = s.HoldAngle; clamped = true; }
                if ((tgt - s.HoldAngle) * dir > 0.01f) { tgt = s.HoldAngle; clamped = true; }
            }
            if (!clamped) return;
            CurAngle(lv) = cur; TargetAngle(lv) = tgt;
            LeverClamps++;
            if (LocalHolds(s) && Time.unscaledTime - s.LastToast > 3f)
            {
                s.LastToast = Time.unscaledTime;
                string text = string.IsNullOrEmpty(s.Text) ? "Wait — the door can't be closed yet" : s.Text;
                Note($"lever '{s.Name}' {s.Id} held back here: {text}");
                Show(text);
            }
        }

        private static bool LocalHolds(Switch s) =>
            Net.IsHost ? Clickables.HolderOf(s.Id, out var h) && h == Net.LocalPeer : Clickables.IsHeld(s.Id);

        // ======================= dev =======================

        internal static IEnumerable<Switch> AllSwitches => _byId.Values;

        internal static bool TryGet(Component c, out Switch s) { s = null; return c != null && _byInstance.TryGetValue(c.GetInstanceID(), out s); }

        /// <summary>Dev: the verdict a press / pull by <paramref name="presser"/> would get now (host).</summary>
        internal static Verdict DevVerdict(Switch s, byte presser)
        {
            if (s.Source is CL_Button b) return Evaluate(PressTargets(s), presser, b.transform.position);
            var l = new List<CloseTarget>(s.AngleOut);
            foreach (var kv in s.Snaps) l.AddRange(kv.Value);
            return Evaluate(l, presser, null);
        }

        public static string Describe() =>
            $"door switches={_byId.Count} accepted={Accepted} refused={Refused} requests={Requests} leverClamps={LeverClamps} held={ClosesHeld}/{ClosesReleased} guards={_guards.Count} permits={PermitsSent}";
    }

    /// <summary>Host → presser (or everybody for a held close): why a door switch did not run.</summary>
    [NetMessage(MsgIds.InteractBase + 35, HostOnly = true, RateLimit = 20)]
    public struct DoorWaitMsg : INetMessage
    {
        public string Text;
        public void Write(BitWriter w) => w.WriteString(Text, 200);
        public void Read(BitReader r) => Text = r.ReadString(200);
    }

    /// <summary>Host → others: may this door-closing lever close its door now (and if not, why)?</summary>
    [NetMessage(MsgIds.InteractBase + 36, HostOnly = true, RateLimit = 60)]
    public struct LeverPermitMsg : INetMessage
    {
        public NetId Id; public bool Allowed; public string Text;
        public void Write(BitWriter w) { Id.Write(w); w.WriteBool(Allowed); w.WriteString(Text ?? "", 200); }
        public void Read(BitReader r) { Id = NetId.Read(r); Allowed = r.ReadBool(); Text = r.ReadString(200); }
    }

    public sealed class DoorSwitchModule : CtModule
    {
        public override string Name => "DoorSwitches";
        public override int Order => 39;   // after Interact (30): seals / lifts are indexed first
        public override void Init() => DoorSwitches.Init();
        public override void Update() { if (Net.IsHost) DoorSwitches.TickHost(); }
        public override void OnSessionStarted() => DoorSwitches.Reset();
        public override void OnSessionEnded(string reason) => DoorSwitches.Reset();
        public override void OnSceneLoaded(string sceneName) => DoorSwitches.Reindex();
    }

    // ======================= patches =======================

    [HarmonyPatch(typeof(CL_HoldLever), "ResolveSnapping")]
    internal static class Patch_CL_HoldLever_ResolveSnapping_DoorGate
    {
        private static void Prefix(CL_HoldLever __instance)
        {
            try { DoorSwitches.BeforeSnapping(__instance); } catch (Exception e) { CtLog.Error("[DoorSwitch] lever", e); }
        }
    }
}
