using System;
using System.Collections.Generic;
using System.Reflection;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Events;

namespace ClimbTogether.Game.Interact
{
    /// <summary>
    /// Lifts (campaign elevators started by a button). Vanilla, see docs/analysis/07-death-mass-lifecycle.md §Lifts:
    /// <list type="bullet">
    /// <item><b>Path lifts</b> ("Interlude 2: Ascend", Campaign_Interlude_Pipeworks_To_Habitation_01/02/03 and _Old):
    /// <c>Tether_Elevator/Elevator-Mover</c> is a UT_PathMover (inactive until <c>StartMove()</c>) that carries the cabin
    /// through 6 path points in three legs. A "Button Press Zone Trigger" inside the cabin makes <c>Prop_Button_04</c>
    /// interactable only while the LOCAL player stands in it; the button calls <c>StartMove()</c>. Leg 1 stops at the
    /// security lock (3 wall buttons → Counter_First resets the button), leg 2 at the seal (button .005 → Counter_Second
    /// starts a countdown whose end calls <c>StartMove()</c> by itself), leg 3 closes the cabin door and rides to the top.
    /// In a session the button was only interactable on the presser's machine: the host refused the replicated press
    /// (CanInteract false) while the presser's own copy already left, so the lift moved on one machine only.</item>
    /// <item><b>Not a lift:</b> Silo→Pipeworks <c>Button.002</c> → <c>Elevator_Fakeout "elevator-drop"</c> is the call
    /// button OUTSIDE an elevator that then crashes empty (players climb on); it stays an ordinary replicated press.</item>
    /// </list>
    /// <para>Now: a lift's start button is accepted by the host only when every living player is inside the cabin (the
    /// cabin's own button zone trigger, else its collider bounds); otherwise the presser sees who is missing. Clients
    /// never start a path lift themselves (StartMove is host-only; a countdown that ends on the host while somebody is
    /// outside waits for them). The host broadcasts the start and the mover's progress (segment, lerp, wait) and clients
    /// correct their own copy, so every machine carries its riders along the same path at the same time; the progress is
    /// world state (<see cref="WorldStateKind.Lift"/>) for late joiners and level requests.</para>
    /// </summary>
    public static class Lifts
    {
        private sealed class Lift
        {
            public NetId Id;
            public UT_PathMover Mover;
            public Animator Anim;
            public Collider Zone;
            public readonly List<CL_Button> Buttons = new List<CL_Button>();
            public bool Pending;
            public float NextWaitMsg, NextSync;
            public int LastValue = int.MinValue;
            public string Name => Mover != null ? Mover.name : Anim != null ? Anim.name : "?";
            public Transform Cabin => Mover != null ? (Mover.moveObject != null ? Mover.moveObject : Mover.transform) : Anim != null ? Anim.transform : null;
        }

        private static readonly Dictionary<int, Lift> _byButton = new Dictionary<int, Lift>();
        private static readonly Dictionary<int, Lift> _byMover = new Dictionary<int, Lift>();
        private static readonly Dictionary<NetId, Lift> _byId = new Dictionary<NetId, Lift>();

        internal static readonly AccessTools.FieldRef<UT_PathMover, int> PointIndex = AccessTools.FieldRefAccess<UT_PathMover, int>("currentPointIndex");
        internal static readonly AccessTools.FieldRef<UT_PathMover, bool> Forward = AccessTools.FieldRefAccess<UT_PathMover, bool>("isMovingForward");
        internal static readonly AccessTools.FieldRef<UT_PathMover, float> Lerp = AccessTools.FieldRefAccess<UT_PathMover, float>("currentLerpTime");
        internal static readonly AccessTools.FieldRef<UT_PathMover, float> Wait = AccessTools.FieldRefAccess<UT_PathMover, float>("currentWaitTime");
        internal static readonly AccessTools.FieldRef<UT_PathMover, float> SegDist = AccessTools.FieldRefAccess<UT_PathMover, float>("currentSegmentDistance");
        internal static readonly AccessTools.FieldRef<UT_PathMover, Vector3> SegStart = AccessTools.FieldRefAccess<UT_PathMover, Vector3>("segmentStartPosition");
        internal static readonly AccessTools.FieldRef<UT_PathMover, Quaternion> SegStartRot = AccessTools.FieldRefAccess<UT_PathMover, Quaternion>("segmentStartRotation");
        internal static readonly AccessTools.FieldRef<UT_PathMover, bool> PlayedStart = AccessTools.FieldRefAccess<UT_PathMover, bool>("hasPlayedStartSound");

        public static int PressesDenied, PressesAccepted, Requests, StartsBlocked, StartsDeferred, Starts, Syncs, Corrections, Snaps;
        [ThreadStatic] private static bool _hostStart;

        public static void Init() => Net.On<LiftMsg>(OnMsg);

        public static void Reset() { _byButton.Clear(); _byMover.Clear(); _byId.Clear(); }

        // ======================= level lifecycle =======================

        public static void OnLevelIndexed(ushort level, Transform root)
        {
            if (!Net.Active || root == null) return;
            var zones = root.GetComponentsInChildren<UT_TriggerZone>(true);
            foreach (var b in root.GetComponentsInChildren<CL_Button>(true))
            {
                if (b == null || !StaticIds.TryGet(b.transform, out _)) continue;
                UT_PathMover mover = null; Animator anim = null;
                try { Scan(b, ref mover, ref anim); } catch (Exception e) { CtLog.Debug("[Lifts] scan: " + e.Message); }
                // only path lifts carry riders. The animator "elevator" found this way (Silo→Pipeworks Elevator_Fakeout)
                // is pressed from OUTSIDE the cabin (Button.002 is the call button) and crashes empty: nobody rides
                // it, so it stays an ordinary replicated press (Clickables) and is not gated.
                if (mover == null)
                {
                    if (anim != null) CtLog.Debug($"[Lifts] '{b.name}' plays elevator animator '{anim.name}': not a ride, not gated");
                    continue;
                }
                Component key = (Component)mover ?? anim;
                if (!StaticIds.TryGet(key.transform, out var id) || !id.IsStatic) continue;
                if (!_byId.TryGetValue(id, out var lift))
                {
                    lift = new Lift { Id = id, Mover = mover, Anim = mover == null ? anim : null };
                    _byId[id] = lift;
                    if (mover != null) _byMover[mover.GetInstanceID()] = lift;
                }
                lift.Buttons.Add(b);
                _byButton[b.GetInstanceID()] = lift;
                if (lift.Zone == null) lift.Zone = ZoneFor(b, zones);
            }
            foreach (var l in _byId.Values)
                if (l.Id.LevelInstance == NetId.LevelInstanceKey(level))
                    CtLog.Info($"[Lifts] level {level}: lift '{l.Name}' {l.Id} ({(l.Mover != null ? "path, " + l.Mover.pathPoints?.Count + " points" : "animator")}), " +
                               $"{l.Buttons.Count} start button(s), cabin zone '{(l.Zone != null ? l.Zone.name : "-")}' {Bounds(l).size}");
        }

        public static void OnLevelForgotten(ushort level)
        {
            ushort key = NetId.LevelInstanceKey(level);
            List<NetId> rm = null;
            foreach (var id in _byId.Keys) if (id.LevelInstance == key) (rm ?? (rm = new List<NetId>())).Add(id);
            if (rm == null) return;
            foreach (var id in rm)
            {
                var l = _byId[id];
                _byId.Remove(id);
                if (l.Mover != null) _byMover.Remove(l.Mover.GetInstanceID());
                foreach (var b in l.Buttons) if (b != null) _byButton.Remove(b.GetInstanceID());
            }
        }

        /// <summary>Does this button's chain start a path mover (StartMove) or an elevator animator?</summary>
        private static void Scan(Component c, ref UT_PathMover mover, ref Animator anim)
        {
            for (var t = c.GetType(); t != null && t != typeof(MonoBehaviour); t = t.BaseType)
                foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly))
                    if (typeof(UnityEventBase).IsAssignableFrom(f.FieldType) && f.GetValue(c) is UnityEventBase ev)
                        Chain(ev, 0, ref mover, ref anim);
        }

        private static void Chain(UnityEventBase ev, int depth, ref UT_PathMover mover, ref Animator anim)
        {
            if (ev == null || depth > 3) return;
            for (int i = 0; i < ev.GetPersistentEventCount(); i++)
            {
                var target = ev.GetPersistentTarget(i);
                string m = ev.GetPersistentMethodName(i) ?? "";
                switch (target)
                {
                    case UT_PathMover pm when m == "StartMove":
                        if (mover == null) mover = pm;
                        break;
                    case Animator a when (m == "SetTrigger" || m == "SetBool") && IsLiftName(a.name):
                        if (anim == null) anim = a;
                        break;
                    case UT_EventController ec when m == "PlayEvent" && ec.events != null:
                        string name = UnityEventArgs.String(ev, i);
                        foreach (var e in ec.events) if (e != null && e.name == name) Chain(e.playEvents, depth + 1, ref mover, ref anim);
                        break;
                }
            }
        }

        private static bool IsLiftName(string n) =>
            n != null && (n.IndexOf("elevator", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("lift", StringComparison.OrdinalIgnoreCase) >= 0);

        /// <summary>The player zone that makes this button interactable (vanilla "Button Press Zone Trigger").</summary>
        private static Collider ZoneFor(CL_Button b, UT_TriggerZone[] zones)
        {
            foreach (var z in zones)
            {
                if (z == null || z.onEnter == null) continue;
                for (int i = 0; i < z.onEnter.GetPersistentEventCount(); i++)
                    if (z.onEnter.GetPersistentTarget(i) is CL_Button tb && tb.transform.parent == b.transform.parent &&
                        z.onEnter.GetPersistentMethodName(i) == "SetInteractable" && UnityEventArgs.Bool(z.onEnter, i))
                    {
                        var col = z.GetComponent<Collider>();
                        if (col != null) return col;
                    }
            }
            return null;
        }

        // ======================= who is inside =======================

        /// <summary>The cabin volume: the button zone when it is active, else the cabin's solid colliders.</summary>
        private static Bounds Bounds(Lift l)
        {
            if (l.Zone != null && l.Zone.gameObject.activeInHierarchy && l.Zone.enabled)
            {
                var zb = l.Zone.bounds;
                zb.Expand(new Vector3(1f, 1.5f, 1f));
                return zb;
            }
            var cabin = l.Cabin;
            if (cabin == null) return new Bounds(Vector3.zero, Vector3.zero);
            bool any = false;
            var b = new Bounds(cabin.position, Vector3.zero);
            foreach (var c in cabin.GetComponentsInChildren<Collider>())
            {
                if (c == null || c.isTrigger || !c.enabled) continue;
                if (!any) { b = c.bounds; any = true; } else b.Encapsulate(c.bounds);
            }
            if (!any) b = new Bounds(cabin.position, new Vector3(4f, 4f, 4f));
            b.Expand(new Vector3(0.5f, 1f, 0.5f));
            return b;
        }

        private static List<string> Outside(Lift l)
        {
            var list = new List<string>();
            var bounds = Bounds(l);
            foreach (var p in PlayerRegistry.All)
            {
                if (p == null || !p.Alive) continue;
                if (!p.IsLocal && p.TargetObject == null) { list.Add(p.Name); continue; }
                if (!bounds.Contains(p.Position)) list.Add(p.Name);
            }
            return list;
        }

        private static string WaitText(List<string> outside) => "The lift won't move yet: waiting for " + string.Join(", ", outside) + " to get in";

        private static void Show(string text)
        {
            try { CL_UIManager.instance?.tipHeader?.ShowText(text); } catch { }
        }

        // ======================= start buttons =======================

        /// <summary>A lift's mover (synced by this class; MoverPhase leaves it alone).</summary>
        internal static bool IsLiftMover(UT_PathMover m) => m != null && _byMover.ContainsKey(m.GetInstanceID());

        public static bool IsLiftButton(CL_Button b) => b != null && _byButton.ContainsKey(b.GetInstanceID());

        /// <summary>CL_Button.Interact prefix (after Hatches, before Clickables). True = run vanilla.</summary>
        internal static bool BeforePress(CL_Button b)
        {
            if (!Net.Active || b == null || !_byButton.TryGetValue(b.GetInstanceID(), out var l)) return true;
            if (Net.Suppressed) { b.active = true; return true; }   // host-accepted press replayed here
            if (Net.IsClient)
            {
                // never mirrored: whether the lift leaves is the host's decision
                Requests++;
                Net.Send(new ButtonPress { Id = IdOf(b) }, Target.Host);
                return false;
            }
            var outside = Outside(l);
            if (outside.Count > 0)
            {
                PressesDenied++;
                string text = WaitText(outside);
                CtLog.Info($"[Lifts] '{b.name}' ({l.Name}) refused: {text}");
                Show(text);
                return false;
            }
            PressesAccepted++;
            b.active = true;   // the vanilla zone trigger only enables it for the host's own player
            CtLog.Info($"[Lifts] every living player is inside lift '{l.Name}': '{b.name}' pressed by the host");
            return true;
        }

        /// <summary>Host, Clickables.OnPress for a client's press of a lift button. False = refused (client told why).</summary>
        internal static bool HostMayPress(CL_Button b, byte sender)
        {
            if (b == null || !_byButton.TryGetValue(b.GetInstanceID(), out var l)) return true;
            var outside = Outside(l);
            if (outside.Count > 0)
            {
                PressesDenied++;
                string text = WaitText(outside);
                CtLog.Info($"[Lifts] '{b.name}' ({l.Name}) pressed by #{sender} refused: {text}");
                Net.Send(new HatchWaitMsg { Text = text }, Target.ToPeer(sender));
                return false;
            }
            PressesAccepted++;
            b.active = true;
            CtLog.Info($"[Lifts] every living player is inside lift '{l.Name}': '{b.name}' pressed by #{sender}");
            return true;
        }

        private static NetId IdOf(Component c) => StaticIds.TryGet(c.transform, out var id) ? id : NetId.None;

        // ======================= path movers =======================

        /// <summary>UT_PathMover.StartMove prefix. True = run vanilla.</summary>
        internal static bool BeforeStartMove(UT_PathMover m)
        {
            if (!Net.Active || m == null || !_byMover.TryGetValue(m.GetInstanceID(), out var l)) return true;
            if (Net.IsClient)
            {
                if (Net.Suppressed) return true;   // host start / relayed host-accepted press
                StartsBlocked++;                   // local countdown etc.: the host decides
                return false;
            }
            if (_hostStart) return true;
            var outside = Outside(l);
            if (outside.Count > 0)
            {
                if (!l.Pending) CtLog.Info($"[Lifts] lift '{l.Name}' start deferred: {WaitText(outside)}");
                l.Pending = true;
                StartsDeferred++;
                return false;
            }
            return true;
        }

        /// <summary>Postfix (host): broadcast the start.</summary>
        internal static void AfterStartMove(UT_PathMover m)
        {
            if (!Net.IsHost || m == null || !m.active || !_byMover.TryGetValue(m.GetInstanceID(), out var l)) return;
            l.Pending = false;
            Starts++;
            CtLog.Info($"[Lifts] lift '{l.Name}' {l.Id} starts (segment {PointIndex(m)})");
            Net.Send(Make(l, LiftMsg.KindStart), Target.Others);
            l.NextSync = Time.time + 0.25f;
        }

        private static LiftMsg Make(Lift l, byte kind)
        {
            var m = l.Mover;
            return new LiftMsg
            {
                Id = l.Id, Kind = kind, Active = m.active, Index = (byte)Mathf.Clamp(PointIndex(m), 0, 255), Forward = Forward(m),
                Lerp = Lerp(m), Wait = Wait(m),
            };
        }

        private static int Encode(UT_PathMover m) =>
            Mathf.Clamp(PointIndex(m), 0, 255) | (m.active ? 1 << 8 : 0) | (Forward(m) ? 1 << 9 : 0) | (Mathf.Clamp(Mathf.RoundToInt(Lerp(m) * 1000f), 0, 1000) << 10);

        /// <summary>Host: progress broadcast (4 Hz while moving), pending starts, world state.</summary>
        internal static void TickHost()
        {
            if (!Net.IsHost || _byId.Count == 0) return;
            float now = Time.time;
            foreach (var l in _byId.Values)
            {
                var m = l.Mover;
                if (m == null) continue;
                if (l.Pending && !m.active)
                {
                    var outside = Outside(l);
                    if (outside.Count == 0)
                    {
                        CtLog.Info($"[Lifts] everybody is in lift '{l.Name}' now: starting the deferred departure");
                        _hostStart = true;
                        try { m.StartMove(); } finally { _hostStart = false; }
                    }
                    else if (now >= l.NextWaitMsg)
                    {
                        l.NextWaitMsg = now + 6f;
                        string text = WaitText(outside);
                        Show(text);
                        Net.Send(new HatchWaitMsg { Text = text }, Target.Others);
                    }
                }
                int value = Encode(m);
                bool changed = value != l.LastValue;
                if ((m.active && now >= l.NextSync) || (changed && ((value >> 8) & 1) != ((l.LastValue >> 8) & 1)))
                {
                    l.NextSync = now + 0.25f;
                    Syncs++;
                    Net.Send(Make(l, LiftMsg.KindSync), Target.Others, Delivery.Reliable);
                }
                if (changed && (PointIndex(m) != (l.LastValue & 0xFF) || ((value >> 8) & 1) != ((l.LastValue >> 8) & 1) || !m.active))
                    WorldStates.Record(m, WorldStateKind.Lift, value);
                l.LastValue = value;
            }
        }

        private static void OnMsg(LiftMsg msg, MessageContext ctx)
        {
            if (Net.IsHost || !ctx.FromHost || !_byId.TryGetValue(msg.Id, out var l) || l.Mover == null) return;
            var m = l.Mover;
            if (msg.Kind == LiftMsg.KindStart)
            {
                if (!m.active) using (InteractScope.Apply()) m.StartMove();
                return;
            }
            Correct(l, msg.Index, msg.Forward, msg.Active, msg.Lerp, msg.Wait);
        }

        /// <summary>Client: bring the local mover to the host's progress (small lerp nudges, snap across segments).</summary>
        private static void Correct(Lift l, int index, bool forward, bool active, float lerp, float wait)
        {
            var m = l.Mover;
            if (m.pathPoints == null || index < 0 || index >= m.pathPoints.Count) return;
            if (PointIndex(m) == index && Forward(m) == forward)
            {
                if (active && !m.active) using (InteractScope.Apply()) m.StartMove();
                if (active && Mathf.Abs(Lerp(m) - lerp) > 0.02f) { Lerp(m) = Mathf.Clamp01(lerp); Wait(m) = wait; Corrections++; }
                return;
            }
            // one node apart while moving: latency, the local copy reaches / the host's copy reached that node itself
            // (keeps the node events: sounds, doors); further apart or stopped: snap to the host's segment
            if (m.active && Mathf.Abs(PointIndex(m) - index) <= 1) return;
            Snap(m, index, forward, active, lerp, wait);
            Snaps++;
        }

        internal static void Snap(UT_PathMover m, int index, bool forward, bool active, float lerp, float wait)
        {
            var pts = m.pathPoints;
            int from = forward ? index - 1 : index + 1;
            if (m.loop && from < 0) from = pts.Count - 1;
            from = Mathf.Clamp(from, 0, pts.Count - 1);
            var start = pts[from].node; var end = pts[index].node;
            if (start == null || end == null || m.moveObject == null) return;
            PointIndex(m) = index; Forward(m) = forward;
            SegStart(m) = start.position; SegStartRot(m) = start.rotation;
            SegDist(m) = Mathf.Max(0.001f, Vector3.Distance(start.position, end.position));
            Lerp(m) = Mathf.Clamp01(lerp); Wait(m) = wait; PlayedStart(m) = lerp > 0f;
            float t = pts[index].useCustomCurve ? pts[index].movementCurve.Evaluate(Lerp(m)) : m.movementCurve.Evaluate(Lerp(m));
            m.moveObject.position = Vector3.Lerp(start.position, end.position, t);
            m.moveObject.rotation = Quaternion.Lerp(start.rotation, end.rotation, t);
            m.active = active;
        }

        /// <summary>Client: world state of kind Lift (join / level request).</summary>
        internal static bool Apply(Transform t, int value)
        {
            var m = t != null ? t.GetComponent<UT_PathMover>() : null;
            if (m == null || !_byMover.TryGetValue(m.GetInstanceID(), out var l)) return false;
            int index = value & 0xFF;
            bool active = ((value >> 8) & 1) != 0, forward = ((value >> 9) & 1) != 0;
            float lerp = ((value >> 10) & 0x3FF) / 1000f;
            if (PointIndex(m) == index && m.active == active && Forward(m) == forward) return false;
            // live sessions get LiftMsg progress; this world state is for joiners / late levels: never fight a ride
            // that is already following the host one node behind or ahead
            if (m.active && Mathf.Abs(PointIndex(m) - index) <= 1) return false;
            Snap(m, index, forward, active, active ? lerp : 0f, 0f);
            Snaps++;
            CtLog.Info($"[Lifts] lift '{l.Name}' set from the host state: segment {index} active {active}");
            return true;
        }

        public static string Describe() =>
            $"lifts={_byId.Count} buttons={_byButton.Count} accepted={PressesAccepted} denied={PressesDenied} requests={Requests} starts={Starts} deferred={StartsDeferred} blocked={StartsBlocked} syncs={Syncs} corrections={Corrections} snaps={Snaps}";

        // ======================= dev helpers (DevModule: tplift, presslift, lifts) =======================

        private static Lift Nearest(Vector3 p)
        {
            Lift best = null; float bd = float.MaxValue;
            foreach (var l in _byId.Values)
            {
                var c = l.Cabin;
                if (c == null || !c.gameObject.activeInHierarchy) continue;
                float d = (c.position - p).sqrMagnitude;
                if (d < bd) { bd = d; best = l; }
            }
            return best;
        }

        /// <summary>Teleport into the nearest lift's cabin (zone centre), or <paramref name="outside"/> m beside it.</summary>
        public static string DevGoLift(ENT_Player player, float outside)
        {
            var l = Nearest(player.transform.position);
            if (l == null) return "no active lift";
            var b = Bounds(l);
            var pos = b.center; pos.y = b.min.y + 2f;
            if (l.Zone != null && l.Zone.gameObject.activeInHierarchy && l.Zone.enabled) pos = l.Zone.bounds.center;
            if (outside > 0f) pos += Vector3.right * (b.extents.x + outside);
            player.Teleport(pos);
            return $"teleported {(outside > 0f ? outside + " m beside" : "into")} lift '{l.Name}' {l.Id} at {pos} (cabin {b.center} size {b.size})";
        }

        public static string DevPressLift(ENT_Player player)
        {
            var l = Nearest(player.transform.position);
            if (l == null) return "no active lift";
            foreach (var b in l.Buttons)
            {
                if (b == null || !b.gameObject.activeInHierarchy) continue;
                b.Interact(Clickable.InteractionInfo.CreateNewInfo(player));
                return $"pressed '{b.name}' of lift '{l.Name}'";
            }
            return "lift has no active start button";
        }

        public static string Dump(Vector3 p)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var l in _byId.Values)
            {
                var c = l.Cabin;
                if (c == null) continue;
                var bb = Bounds(l);
                sb.Append($"'{l.Name}' {l.Id} cabin y {c.position.y:0.0} d {Vector3.Distance(c.position, p):0}m box {bb.center}/{bb.size} buttons");
                foreach (var b in l.Buttons) if (b != null) sb.Append(' ').Append(b.transform.position);
                if (l.Anim != null)
                {
                    sb.Append(" colliders");
                    foreach (var col in l.Anim.GetComponentsInChildren<Collider>(true))
                        if (col != null) sb.Append($" {col.name}{(col.isTrigger ? "(T)" : "")}{(col.enabled && col.gameObject.activeInHierarchy ? "" : "(off)")}@{col.bounds.center}/{col.bounds.size}");
                }
                if (l.Mover != null) sb.Append($" active {l.Mover.active} seg {PointIndex(l.Mover)} lerp {Lerp(l.Mover):0.00} wait {Wait(l.Mover):0.0} pending {l.Pending}");
                if (Net.IsHost) sb.Append($" outside [{string.Join(",", Outside(l))}]");
                sb.Append("; ");
            }
            return sb.ToString();
        }
    }

    /// <summary>Host → clients: a path lift started (Kind 0) or its progress (Kind 1).</summary>
    [NetMessage(MsgIds.WorldBase + 19, HostOnly = true)]
    public struct LiftMsg : INetMessage
    {
        public const byte KindStart = 0, KindSync = 1;
        public NetId Id; public byte Kind; public bool Active; public byte Index; public bool Forward; public float Lerp; public float Wait;
        public void Write(BitWriter w)
        {
            Id.Write(w); w.WriteByte(Kind); w.WriteBool(Active); w.WriteByte(Index); w.WriteBool(Forward); w.WriteFloat(Lerp); w.WriteFloat(Wait);
        }
        public void Read(BitReader r)
        {
            Id = NetId.Read(r); Kind = r.ReadByte(); Active = r.ReadBool(); Index = r.ReadByte(); Forward = r.ReadBool(); Lerp = r.ReadFloat(); Wait = r.ReadFloat();
        }
    }

    [HarmonyPatch(typeof(UT_PathMover), nameof(UT_PathMover.StartMove))]
    internal static class Patch_UT_PathMover_StartMove
    {
        private static bool Prefix(UT_PathMover __instance) => Lifts.BeforeStartMove(__instance);
        private static void Postfix(UT_PathMover __instance) { if (Net.IsHost) Lifts.AfterStartMove(__instance); }
    }
}
