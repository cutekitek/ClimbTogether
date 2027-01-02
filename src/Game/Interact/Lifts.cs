using System;
using System.Collections.Generic;
using System.Reflection;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Events;

namespace ClimbTogether.Game.Interact
{
    public static class Lifts
    {
        private sealed class Lift
        {
            public NetId Id;
            public ushort Level;
            public UT_PathMover Mover;
            public Animator Anim;
            public Collider Zone;
            public readonly List<CL_Button> Buttons = new List<CL_Button>();
            public bool Pending;
            public float DeferredAt, NextWaitMsg, NextSync;
            public int LastValue = int.MinValue;
            public bool HasZoneBox;
            public Vector3 ZoneCenter, ZoneHalf;
            public bool Departed;
            public readonly HashSet<byte> Riders = new HashSet<byte>();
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


        public static void OnLevelIndexed(ushort level, Transform root)
        {
            if (!Net.Active || root == null) return;
            var zones = root.GetComponentsInChildren<UT_TriggerZone>(true);
            foreach (var b in root.GetComponentsInChildren<CL_Button>(true))
            {
                if (b == null || !StaticIds.TryGet(b.transform, out _)) continue;
                UT_PathMover mover = null; Animator anim = null;
                try { Scan(b, ref mover, ref anim); } catch (Exception e) { CtLog.Debug("[Lifts] scan: " + e.Message); }
                if (mover == null)
                {
                    if (anim != null) CtLog.Debug($"[Lifts] '{b.name}' plays elevator animator '{anim.name}': not a ride, not gated");
                    continue;
                }
                Component key = (Component)mover ?? anim;
                if (!StaticIds.TryGet(key.transform, out var id) || !id.IsStatic) continue;
                if (!_byId.TryGetValue(id, out var lift))
                {
                    lift = new Lift { Id = id, Level = level, Mover = mover, Anim = mover == null ? anim : null };
                    _byId[id] = lift;
                    if (mover != null) _byMover[mover.GetInstanceID()] = lift;
                }
                lift.Buttons.Add(b);
                _byButton[b.GetInstanceID()] = lift;
                if (lift.Zone == null) lift.Zone = ZoneFor(b, zones);
                CaptureZone(lift);
            }
            foreach (var l in _byId.Values)
                if (l.Id.LevelInstance == NetId.LevelInstanceKey(level))
                    CtLog.Info($"[Lifts] level {level}: lift '{l.Name}' {l.Id} ({(l.Mover != null ? "path, " + l.Mover.pathPoints?.Count + " points" : "animator")}), " +
                               $"{l.Buttons.Count} start button(s), cabin zone '{(l.Zone != null ? l.Zone.name : "-")}' {Bounds(l).size}");
        }

        public static void OnLevelForgotten(ushort level) =>
            LevelKeys.Forget(_byId, level, (_, l) =>
            {
                if (l.Mover != null) _byMover.Remove(l.Mover.GetInstanceID());
                foreach (var b in l.Buttons) if (b != null) _byButton.Remove(b.GetInstanceID());
            });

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


        public const float ZoneMargin = 0.75f;

        private static void CaptureZone(Lift l)
        {
            var z = l.Zone;
            if (z == null) return;
            if (z is BoxCollider bc) { l.ZoneCenter = bc.center; l.ZoneHalf = bc.size * 0.5f; l.HasZoneBox = true; return; }
            if (!z.gameObject.activeInHierarchy || !z.enabled) return;
            var wb = z.bounds;
            if (wb.size.sqrMagnitude < 1e-4f) return;
            var t = z.transform; var s = t.lossyScale;
            l.ZoneCenter = t.InverseTransformPoint(wb.center);
            l.ZoneHalf = new Vector3(wb.extents.x / Mathf.Max(1e-3f, Mathf.Abs(s.x)), wb.extents.y / Mathf.Max(1e-3f, Mathf.Abs(s.y)), wb.extents.z / Mathf.Max(1e-3f, Mathf.Abs(s.z)));
            l.HasZoneBox = true;
        }

        private static bool InCabin(Lift l, Vector3 world)
        {
            if (l.Zone != null && !l.HasZoneBox) CaptureZone(l);
            if (l.Zone == null || !l.HasZoneBox) return Bounds(l).Contains(world);
            var t = l.Zone.transform; var s = t.lossyScale;
            var d = t.InverseTransformPoint(world) - l.ZoneCenter;
            return Mathf.Abs(d.x) <= l.ZoneHalf.x + ZoneMargin / Mathf.Max(1e-3f, Mathf.Abs(s.x))
                && Mathf.Abs(d.y) <= l.ZoneHalf.y + ZoneMargin / Mathf.Max(1e-3f, Mathf.Abs(s.y))
                && Mathf.Abs(d.z) <= l.ZoneHalf.z + ZoneMargin / Mathf.Max(1e-3f, Mathf.Abs(s.z));
        }

        private static Bounds Bounds(Lift l)
        {
            if (l.Zone != null && !l.HasZoneBox) CaptureZone(l);
            if (l.Zone != null && l.HasZoneBox)
            {
                var zb = BoxCorners.World(l.Zone.transform, l.ZoneCenter, l.ZoneHalf);
                zb.Expand(ZoneMargin * 2f);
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

        private const float CountdownGrace = 10f;
        private const float PresserReach = 5f;

        private static bool AtButton(CL_Button b, NetPlayer p) => (p.Position - b.transform.position).sqrMagnitude <= PresserReach * PresserReach;

        private static bool Ahead(Lift l, NetPlayer p, bool countdown)
        {
            var cabin = Bounds(l);
            if (countdown && p.Position.y > cabin.max.y) return true;
            if (p.Level == LevelSpace.NoLevel || (p.Level == l.Level && !countdown)) return false;
            return ZoneProgress.Passed(l.Level, cabin, p) == ZoneProgress.Verdict.Passed;
        }

        private static bool AnyoneAboardOrAhead(Lift l)
        {
            foreach (var p in PlayerRegistry.InRun)
                if (p != null && p.Alive && (p.IsLocal || p.TargetObject != null) && (InCabin(l, p.Position) || Ahead(l, p, true))) return true;
            return false;
        }

        private static List<string> Outside(Lift l, CL_Button pressed = null, byte presser = NetConst.InvalidPeer, bool countdown = false)
        {
            var list = new List<string>();
            PruneRiders(l);
            foreach (var p in PlayerRegistry.InRun)
            {
                if (p == null || !p.Alive) continue;
                if (l.Departed && !l.Riders.Contains(p.Peer)) continue;
                if (!p.IsLocal && p.TargetObject == null) { list.Add(p.Name); continue; }
                if (InCabin(l, p.Position) || Ahead(l, p, countdown)) continue;
                if (pressed != null && p.Peer == presser && AtButton(pressed, p)) continue;
                list.Add(p.Name);
            }
            return list;
        }

        private static void PruneRiders(Lift l)
        {
            if (!l.Departed || l.Riders.Count == 0) return;
            List<byte> gone = null;
            foreach (var peer in l.Riders)
            {
                var p = PlayerRegistry.Get(peer);
                if (p == null || !p.Alive) (gone ?? (gone = new List<byte>())).Add(peer);
            }
            if (gone == null) return;
            foreach (var peer in gone)
            {
                l.Riders.Remove(peer);
                CtLog.Info($"[Lifts] lift '{l.Name}': #{peer} died or left during the ride; not waited for any more");
            }
        }

        private static void TakeRiders(Lift l)
        {
            l.Riders.Clear();
            foreach (var p in PlayerRegistry.InRun)
                if (p != null && p.Alive && (p.IsLocal || p.TargetObject != null) && InCabin(l, p.Position)) l.Riders.Add(p.Peer);
            l.Departed = true;
            CtLog.Info($"[Lifts] lift '{l.Name}' riders: [{string.Join(",", l.Riders)}]");
        }


        internal static bool IsLiftMover(UT_PathMover m) => m != null && _byMover.ContainsKey(m.GetInstanceID());

        public static bool IsLiftButton(CL_Button b) => b != null && (_byButton.ContainsKey(b.GetInstanceID()) || Rides.IsRideButton(b));

        internal static bool BeforePress(CL_Button b)
        {
            if (!Net.Active || b == null) return true;
            if (!_byButton.TryGetValue(b.GetInstanceID(), out var l)) return Rides.BeforePress(b);
            if (Net.Suppressed) { b.active = true; return true; }
            if (Net.IsClient)
            {
                Requests++;
                Net.Send(new ButtonPress { Id = IdOf(b) }, Target.Host);
                return false;
            }
            var outside = Outside(l, b, Net.LocalPeer);
            if (outside.Count > 0)
            {
                PressesDenied++;
                string text = RideMath.WaitText("lift", outside);
                CtLog.Info($"[Lifts] '{b.name}' ({l.Name}) refused: {text}");
                TipText.Show(text);
                return false;
            }
            PressesAccepted++;
            b.active = true;
            CtLog.Info($"[Lifts] {(l.Departed ? "every rider still alive" : "every living player")} is inside lift '{l.Name}': '{b.name}' pressed by the host");
            return true;
        }

        internal static bool HostMayPress(CL_Button b, byte sender)
        {
            if (b == null) return true;
            if (!_byButton.TryGetValue(b.GetInstanceID(), out var l)) return Rides.HostMayPress(b, sender);
            var outside = Outside(l, b, sender);
            if (outside.Count > 0)
            {
                PressesDenied++;
                string text = RideMath.WaitText("lift", outside);
                CtLog.Info($"[Lifts] '{b.name}' ({l.Name}) pressed by #{sender} refused: {text}");
                Net.Send(new HatchWaitMsg { Text = text }, Target.ToPeer(sender));
                return false;
            }
            PressesAccepted++;
            b.active = true;
            CtLog.Info($"[Lifts] {(l.Departed ? "every rider still alive" : "every living player")} is inside lift '{l.Name}': '{b.name}' pressed by #{sender}");
            return true;
        }

        private static NetId IdOf(Component c) => StaticIds.TryGet(c.transform, out var id) ? id : NetId.None;


        internal static bool BeforeStartMove(UT_PathMover m)
        {
            if (!Net.Active || m == null || !_byMover.TryGetValue(m.GetInstanceID(), out var l)) return true;
            if (Net.IsClient)
            {
                if (Net.Suppressed) return true;
                StartsBlocked++;
                return false;
            }
            if (_hostStart) return true;
            var outside = Outside(l, countdown: true);
            if (outside.Count > 0)
            {
                if (!l.Pending)
                {
                    l.DeferredAt = Time.time;
                    l.NextWaitMsg = 0f;
                    CtLog.Info($"[Lifts] lift '{l.Name}' start deferred: {RideMath.WaitText("lift", outside)}");
                }
                l.Pending = true;
                StartsDeferred++;
                return false;
            }
            return true;
        }

        internal static void AfterStartMove(UT_PathMover m)
        {
            if (!Net.IsHost || m == null || !m.active || !_byMover.TryGetValue(m.GetInstanceID(), out var l)) return;
            l.Pending = false;
            Starts++;
            CtLog.Info($"[Lifts] lift '{l.Name}' {l.Id} starts (segment {PointIndex(m)})");
            TakeRiders(l);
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

        internal static void TickHost()
        {
            if (!Net.IsHost || _byId.Count == 0) return;
            float now = Time.time;
            foreach (var l in _byId.Values)
            {
                var m = l.Mover;
                if (m == null) continue;
                PruneRiders(l);
                if (l.Pending && !m.active)
                {
                    var outside = Outside(l, countdown: true);
                    bool leaving = outside.Count > 0 && AnyoneAboardOrAhead(l);
                    if (!leaving) l.DeferredAt = now;
                    float left = l.DeferredAt + CountdownGrace - now;
                    if (outside.Count == 0 || (leaving && left <= 0f))
                    {
                        CtLog.Info(outside.Count == 0
                            ? $"[Lifts] nobody is missing from lift '{l.Name}' now: starting the deferred departure"
                            : $"[Lifts] lift '{l.Name}' leaves without {string.Join(", ", outside)}: the countdown is over");
                        _hostStart = true;
                        try { m.StartMove(); } finally { _hostStart = false; }
                    }
                    else if (now >= l.NextWaitMsg)
                    {
                        l.NextWaitMsg = now + (leaving ? 4f : 6f);
                        string text = leaving
                            ? $"The lift leaves in {Mathf.CeilToInt(left)} s without {string.Join(", ", outside)}"
                            : RideMath.WaitText("lift", outside);
                        TipText.Show(text);
                        Net.Send(new HatchWaitMsg { Text = text }, Target.Others);
                    }
                }
                int value = Encode(m);
                bool changed = value != l.LastValue;
                bool flipped = changed && ((value >> 8) & 1) != ((l.LastValue >> 8) & 1);
                if ((m.active && now >= l.NextSync) || flipped)
                {
                    l.NextSync = now + 0.25f;
                    Syncs++;
                    Net.Send(Make(l, LiftMsg.KindSync), Target.Others, flipped ? Delivery.Reliable : Delivery.Unreliable);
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

        internal static bool Apply(Transform t, int value)
        {
            var m = t != null ? t.GetComponent<UT_PathMover>() : null;
            if (m == null || !_byMover.TryGetValue(m.GetInstanceID(), out var l)) return false;
            int index = value & 0xFF;
            bool active = ((value >> 8) & 1) != 0, forward = ((value >> 9) & 1) != 0;
            float lerp = ((value >> 10) & 0x3FF) / 1000f;
            if (PointIndex(m) == index && m.active == active && Forward(m) == forward) return false;
            if (m.active && Mathf.Abs(PointIndex(m) - index) <= 1) return false;
            Snap(m, index, forward, active, active ? lerp : 0f, 0f);
            Snaps++;
            CtLog.Info($"[Lifts] lift '{l.Name}' set from the host state: segment {index} active {active}");
            return true;
        }

        public static string Describe() =>
            $"lifts={_byId.Count} buttons={_byButton.Count} accepted={PressesAccepted} denied={PressesDenied} requests={Requests} starts={Starts} deferred={StartsDeferred} blocked={StartsBlocked} syncs={Syncs} corrections={Corrections} snaps={Snaps}";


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

        public static string DevGoLift(ENT_Player player, float outside)
        {
            var l = Nearest(player.transform.position);
            if (l == null) return "no active lift";
            var b = Bounds(l);
            var pos = b.center; pos.y = b.min.y + 2f;
            if (l.Zone != null && l.HasZoneBox) pos = l.Zone.transform.TransformPoint(l.ZoneCenter);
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

        public static string DevInfo()
        {
            var sb = new System.Text.StringBuilder();
            foreach (var l in _byId.Values)
            {
                var c = l.Cabin;
                sb.Append($"\n  lift '{l.Name}' {l.Id} cabin={(c != null ? c.position.ToString() : "-")}");
                if (l.Zone != null)
                    sb.Append($" zone '{l.Zone.name}' ({l.Zone.GetType().Name}, box {(l.HasZoneBox ? l.ZoneCenter + "/" + l.ZoneHalf * 2f : "-")}) path {PathOf(l.Zone.transform)} active={l.Zone.gameObject.activeInHierarchy} enabled={l.Zone.enabled} bounds {l.Zone.bounds.center}/{l.Zone.bounds.size}");
                else sb.Append(" zone -");
                var bb = Bounds(l);
                sb.Append($" gate box {bb.center}/{bb.size}");
                if (l.Mover != null) sb.Append($" mover active={l.Mover.active} seg={PointIndex(l.Mover)}/{l.Mover.pathPoints?.Count} fwd={Forward(l.Mover)} lerp={Lerp(l.Mover):0.00} wait={Wait(l.Mover):0.0}");
                sb.Append($" pending={l.Pending} departed={l.Departed} riders=[{string.Join(",", l.Riders)}]");
                foreach (var b in l.Buttons)
                    if (b != null) sb.Append($"\n    button '{b.name}' path {PathOf(b.transform)} go={b.gameObject.activeInHierarchy} active={b.active} canInteract={SafeCan(b)} pos {b.transform.position}");
                foreach (var p in PlayerRegistry.InRun)
                    if (p != null) sb.Append($"\n    player {p} pos {p.Position} target={(p.TargetObject != null)} inside={InCabin(l, p.Position)}");
            }
            return sb.ToString();
        }

        public static bool DevStoppedAt(Vector3 p, int index)
        {
            var l = Nearest(p);
            return l != null && l.Mover != null && !l.Mover.active && PointIndex(l.Mover) == index;
        }

        private static bool SafeCan(CL_Button b) { try { return b.CanInteract(); } catch { return false; } }

        private static string PathOf(Transform t)
        {
            string s = t.name;
            for (var p = t.parent; p != null && p.GetComponent<M_Level>() == null; p = p.parent) s = p.name + "/" + s;
            return s;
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

    [NetMessage(MsgIds.InteractBase + 64, HostOnly = true)]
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
        private static bool Prefix(UT_PathMover __instance, out bool __state)
        {
            __state = __instance != null && __instance.active;
            return __state || Lifts.BeforeStartMove(__instance);
        }

        private static void Postfix(UT_PathMover __instance, bool __state) { if (Net.IsHost && !__state) Lifts.AfterStartMove(__instance); }
    }
}
