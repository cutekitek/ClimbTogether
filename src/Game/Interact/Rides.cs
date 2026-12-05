using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Events;

namespace ClimbTogether.Game.Interact
{
    /// <summary>
    /// Animator rides: scripted vehicles whose whole trip is one Animator clip started by a level chain. Vanilla (level
    /// dumps, docs/STATUS.md "Nest elevator and Abyss tram"):
    /// <list type="bullet">
    /// <item><b>Nest elevator</b> (<c>Campaign_Interlude_Abyss_To_Nest_01_SafeArea</c>, the Nest waiting room):
    /// <c>Prop_Button_03</c> opens the cab doors; a hit on the cable (<c>DamageTrigger</c>, a UT_Damage whose
    /// DamageEvent plays a 1 s UT_Timer) runs <c>Habitation_Elevator_Blue_01</c> "elevator-drop" → Animator
    /// <c>SetTrigger("Drop")</c>; 3 s later "elevator-crash" (mass hands, lights off, cable hidden). With the Pitons
    /// and Beans binding the call button also damages the cable 4 s later. Only the machine whose player hit the
    /// cable dropped (the host heard of a client's hit through Breakables, but nobody heard of the host's).</item>
    /// <item><b>Abyss tram</b> (<c>Campaign_Interlude_Habitation_To_Abyss_01</c>, save id TRAM, the waiting room before
    /// the Abyss): <c>Trigger Button Enabler</c> makes <c>Prop_Button_03.01</c> interactable only while the LOCAL
    /// player stands in the tram; the press (walls on, achievement) plays a 1 s UT_Timer → Animator
    /// <c>M4_Interlude_Collapse_Anim.01.SetTrigger("play")</c>: the tram runs, brakes, the line collapses, the doors
    /// open. <c>UT_TramPlatformZone</c> (UT_SoftParentZone) carries the local player only. The host refused a client's
    /// press (CanInteract false: the zone only enabled it on the presser's machine) while the presser's own copy left.</item>
    /// </list>
    /// <para>Now (host-authoritative): a boarded ride (the tram: a soft-parent zone or a button zone) leaves only when
    /// every living player is inside that volume (the "Ascend" lift rule); otherwise the starter sees who is missing. A
    /// bare cab (the Nest elevator: nobody rides it, its drop kills whoever stands in it) is never gated: whoever drops
    /// it drops it for everybody. The start (the ride's start timer) runs on the host and is sent to everybody (<see cref="RideGoMsg"/>),
    /// so each machine plays the same clip; the host reports its progress (<see cref="RideSyncMsg"/>) and clients play
    /// their animator a little faster or slower (fast-forward when far behind, never a jump, so every animation event
    /// still fires in order). Late levels, joiners and rejoiners ask the host (<see cref="RideQueryMsg"/>) and
    /// fast-forward a ride that already left.</para>
    /// </summary>
    public static class Rides
    {
        internal sealed class Ride
        {
            public NetId Id;
            public Animator Anim;
            public string Label = "ride";
            public readonly List<UT_Timer> Timers = new List<UT_Timer>();
            public readonly List<CL_Button> Buttons = new List<CL_Button>();
            // gate volume: a box in Space's local space
            public Transform Space; public Vector3 Center, Half; public bool Unscaled; public string VolumeKind = "-";
            /// <summary>Cab volumes: the cab mesh centre (local), where tpride puts a player.</summary>
            public Vector3 MeshCenter;
            /// <summary>
            /// Boarded rides (a soft-parent zone or a button zone: the tram) leave only with every living player inside.
            /// A bare cab (the Nest elevator) is not boarded: its drop is a set piece that kills whoever stands in it, so
            /// it is never gated (gating would wait for the team to stand in the death trap).
            /// </summary>
            public bool Gated = true;
            // this machine
            public bool Started; public float StartedAt;
            public bool IdleKnown; public int IdleHash;
            public bool Triggered, Finished; public float AnimElapsed; public float BaseSpeed = 1f;
            // host
            public float NextSync, NextWaitMsg, NextRequest;
            // client: last host report
            public bool HostKnown, HostTriggered, HostFinished; public float HostElapsed, HostAt;
            public float Speed = 1f;
            public string Name => Anim != null ? Anim.name : "?";
            public override string ToString() => $"{Label} '{Name}' {Id}";
        }

        private static readonly Dictionary<NetId, Ride> _byId = new Dictionary<NetId, Ride>();
        private static readonly Dictionary<int, Ride> _byTimer = new Dictionary<int, Ride>();
        private static readonly Dictionary<int, Ride> _byButton = new Dictionary<int, Ride>();
        /// <summary>Client: host starts / reports for rides whose level is not indexed here yet.</summary>
        private static readonly Dictionary<NetId, (NetId timer, RideSyncMsg sync, bool hasSync)> _pending = new Dictionary<NetId, (NetId, RideSyncMsg, bool)>();

        internal static readonly AccessTools.FieldRef<UT_Timer, float> TimerCur = AccessTools.FieldRefAccess<UT_Timer, float>("curTime");
        internal static readonly AccessTools.FieldRef<UT_Timer, bool> TimerRunning = AccessTools.FieldRefAccess<UT_Timer, bool>("running");

        /// <summary>How far outside the ride volume a player may stand and still count as in (m, every axis).</summary>
        public const float Margin = 0.75f;
        /// <summary>A cab's volume reaches this far above its mesh (players on the roof, at the cable).</summary>
        public const float CabRoof = 3f;

        public static int Refused, Accepted, Requests, Blocked, Gos, GosApplied, Syncs, Queries, Pending;
        [ThreadStatic] private static bool _hostStart;

        public static void Init()
        {
            Net.On<RideRequestMsg>(OnRequest);
            Net.On<RideGoMsg>(OnGo);
            Net.On<RideSyncMsg>(OnSync);
            Net.On<RideQueryMsg>(OnQuery);
        }

        public static void Reset() { ZoneRides.Reset(); _byId.Clear(); _byTimer.Clear(); _byButton.Clear(); _pending.Clear(); }

        // ============================== detection ==============================

        /// <summary>
        /// Animators that carry players: the ones with a soft-parent zone under them, and cabs by name. The Silo→Pipeworks
        /// <c>Elevator_Fakeout</c> (no zone, no cab) is a call button outside an elevator that crashes empty: not a ride.
        /// </summary>
        internal static bool IsCarrier(Animator a, out string label)
        {
            label = null;
            if (a == null) return false;
            var sp = a.GetComponentInChildren<UT_SoftParentZone>(true);
            if (sp != null) { label = Regex.IsMatch(sp.name + "/" + PathOf(sp.transform, a.transform), "tram", RegexOptions.IgnoreCase) ? "tram" : "ride"; return true; }
            if (CabOf(a.transform) != null) { label = "elevator"; return true; }
            return false;
        }

        /// <summary>A child named "..._Cab" (not "_Cable"): the elevator cab players stand in.</summary>
        internal static Transform CabOf(Transform root)
        {
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
                if (t != root && Regex.IsMatch(t.name, @"(^|[_ ])Cab($|[_ .])", RegexOptions.IgnoreCase) && t.GetComponent<MeshFilter>() != null) return t;
            return null;
        }

        /// <summary>Walk a UnityEvent chain (UT_Timer.Play → end / time events, UT_EventController.PlayEvent) to Animator calls.</summary>
        internal static void Walk(UnityEventBase ev, int depth, UT_Timer via, HashSet<object> seen, Action<Animator, UT_Timer, string> hit)
        {
            if (ev == null || depth > 5) return;
            for (int i = 0; i < ev.GetPersistentEventCount(); i++)
            {
                var target = ev.GetPersistentTarget(i);
                string m = ev.GetPersistentMethodName(i) ?? "";
                switch (target)
                {
                    case Animator a when m == "SetTrigger" || m == "Play" || m == "SetBool":
                        hit(a, via, m + "(" + UnityEventArgs.String(ev, i) + ")");
                        break;
                    case UT_Timer t when m == "Play":
                        if (!seen.Add(t)) break;
                        Walk(t.endEvent, depth + 1, t, seen, hit);
                        if (t.otherEvents != null) foreach (var oe in t.otherEvents) if (oe != null) Walk(oe.timeEvent, depth + 1, t, seen, hit);
                        break;
                    case UT_EventController ec when m == "PlayEvent" && ec.events != null:
                        string name = UnityEventArgs.String(ev, i);
                        foreach (var e in ec.events) if (e != null && e.name == name && seen.Add(e)) Walk(e.playEvents, depth + 1, via, seen, hit);
                        break;
                }
            }
        }

        /// <summary>Every UnityEvent field of a component (public instance fields up the type chain).</summary>
        internal static IEnumerable<(string field, UnityEventBase ev)> Events(Component c)
        {
            for (var t = c.GetType(); t != null && t != typeof(MonoBehaviour) && t != typeof(Component); t = t.BaseType)
                foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly))
                    if (typeof(UnityEventBase).IsAssignableFrom(f.FieldType) && f.GetValue(c) is UnityEventBase ev) yield return (f.Name, ev);
        }

        /// <summary>Starters of every carrier animator under <paramref name="root"/> (level prefab or level instance).</summary>
        internal static Dictionary<Animator, (string label, List<UT_Timer> timers, List<CL_Button> buttons, List<string> other)> Find(Transform root)
        {
            var res = new Dictionary<Animator, (string, List<UT_Timer>, List<CL_Button>, List<string>)>();
            foreach (var c in root.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (c == null) continue;
                var seen = new HashSet<object>();
                if (c is UT_Timer self) seen.Add(self);
                foreach (var (field, ev) in Events(c))
                {
                    UT_Timer via = c is UT_Timer st ? st : null;
                    Walk(ev, 0, via, seen, (a, t, call) =>
                    {
                        if (!IsCarrier(a, out var label)) return;
                        if (!res.TryGetValue(a, out var r)) res[a] = r = (label, new List<UT_Timer>(), new List<CL_Button>(), new List<string>());
                        if (t != null && !r.Item2.Contains(t)) r.Item2.Add(t);
                        if (c is CL_Button b && !r.Item3.Contains(b)) r.Item3.Add(b);
                        if (t == null && !(c is CL_Button)) r.Item4.Add($"{c.GetType().Name} '{c.name}'.{field} -> {call} (no timer: not gated)");
                    });
                }
            }
            return res;
        }

        public static void OnLevelIndexed(ushort level, Transform root)
        {
            if (!Net.Active || root == null) return;
            try { ZoneRides.OnLevelIndexed(level, root); } catch (Exception e) { CtLog.Warn("[Rides] zone rides: " + e.Message); }
            Dictionary<Animator, (string label, List<UT_Timer> timers, List<CL_Button> buttons, List<string> other)> found;
            try { found = Find(root); } catch (Exception e) { CtLog.Warn("[Rides] scan: " + e.Message); return; }
            foreach (var kv in found)
            {
                var a = kv.Key;
                if (!StaticIds.TryGet(a.transform, out var id) || !id.IsStatic) continue;
                if (!_byId.TryGetValue(id, out var r)) _byId[id] = r = new Ride { Id = id, Anim = a, Label = kv.Value.label };
                foreach (var t in kv.Value.timers) { if (!r.Timers.Contains(t)) r.Timers.Add(t); _byTimer[t.GetInstanceID()] = r; }
                foreach (var b in kv.Value.buttons) { if (!r.Buttons.Contains(b)) r.Buttons.Add(b); _byButton[b.GetInstanceID()] = r; }
                Volume(r, root);
                CtLog.Info($"[Rides] level {level}: {r} start timers [{string.Join(",", r.Timers.ConvertAll(t => t.name))}] buttons [{string.Join(",", r.Buttons.ConvertAll(b => b.name))}] volume {r.VolumeKind} {Box(r).size}{(r.Gated ? " (gated: everybody in)" : " (not boarded: no gate)")}");
                foreach (var o in kv.Value.other) CtLog.Info("[Rides]   " + o);
            }
            if (Net.IsClient)
            {
                ApplyPending();
                // a ride may have left before this level existed here (join, rejoin, late level): ask the host
                bool any = ZoneRides.AnyIn(level);
                foreach (var r in _byId.Values) if (r.Id.LevelInstance == NetId.LevelInstanceKey(level)) { any = true; break; }
                if (any) { Queries++; Net.Send(new RideQueryMsg { Level = level }, Target.Host); }
            }
        }

        public static void OnLevelForgotten(ushort level)
        {
            ZoneRides.OnLevelForgotten(level);
            ushort key = NetId.LevelInstanceKey(level);
            var rm = new List<NetId>();
            foreach (var id in _byId.Keys) if (id.LevelInstance == key) rm.Add(id);
            foreach (var id in rm)
            {
                var r = _byId[id];
                _byId.Remove(id);
                foreach (var t in r.Timers) if (t != null) _byTimer.Remove(t.GetInstanceID());
                foreach (var b in r.Buttons) if (b != null) _byButton.Remove(b.GetInstanceID());
            }
        }

        /// <summary>
        /// The ride's gate volume: its soft-parent zone (exactly what carries players: the whole tram), else the zone that
        /// enables its button, else its cab (+ roof).
        /// </summary>
        private static void Volume(Ride r, Transform root)
        {
            var sp = r.Anim.GetComponentInChildren<UT_SoftParentZone>(true);
            if (sp != null)
            {
                // UT_SoftParentZone scans OverlapBox(TransformPoint(center), extents, rotation): extents in world metres
                r.Space = sp.transform; r.Center = sp.bounds.center; r.Half = sp.bounds.extents; r.Unscaled = true;
                r.VolumeKind = "soft-parent zone '" + sp.name + "'";
                return;
            }
            foreach (var z in root.GetComponentsInChildren<UT_TriggerZone>(true))
            {
                if (z == null || z.onEnter == null) continue;
                for (int i = 0; i < z.onEnter.GetPersistentEventCount(); i++)
                    if (z.onEnter.GetPersistentTarget(i) is CL_Button tb && r.Buttons.Contains(tb) && z.onEnter.GetPersistentMethodName(i) == "SetInteractable" &&
                        z.GetComponent<BoxCollider>() is BoxCollider bc)
                    {
                        r.Space = bc.transform; r.Center = bc.center; r.Half = bc.size * 0.5f; r.VolumeKind = "zone '" + z.name + "'";
                        return;
                    }
            }
            var cab = CabOf(r.Anim.transform);
            var mf = cab != null ? cab.GetComponent<MeshFilter>() : null;
            if (mf != null && mf.sharedMesh != null)
            {
                var b = mf.sharedMesh.bounds;
                // the roof reach is in world metres along the local axis that points up in the world (the Nest cab is
                // an imported mesh: its local -z is the world's up)
                var up = cab.InverseTransformDirection(Vector3.up);
                int ax = Mathf.Abs(up.x) > Mathf.Abs(up.y) ? (Mathf.Abs(up.x) > Mathf.Abs(up.z) ? 0 : 2) : (Mathf.Abs(up.y) > Mathf.Abs(up.z) ? 1 : 2);
                float sign = up[ax] >= 0f ? 1f : -1f;
                float reach = CabRoof / Mathf.Max(1e-3f, Mathf.Abs(cab.lossyScale[ax]));
                var half = b.extents; half[ax] += reach * 0.5f;
                var center = b.center; center[ax] += sign * reach * 0.5f;
                r.Space = cab; r.Center = center; r.Half = half; r.MeshCenter = b.center; r.VolumeKind = "cab '" + cab.name + "'"; r.Gated = false;
            }
        }

        // ============================== gate ==============================

        internal static bool Inside(Ride r, Vector3 world)
        {
            if (r.Space == null) return true;   // no volume known: never block
            if (r.Unscaled)
            {
                var w = Quaternion.Inverse(r.Space.rotation) * (world - r.Space.TransformPoint(r.Center));
                return Mathf.Abs(w.x) <= r.Half.x + Margin && Mathf.Abs(w.y) <= r.Half.y + Margin && Mathf.Abs(w.z) <= r.Half.z + Margin;
            }
            var s = r.Space.lossyScale;
            var d = r.Space.InverseTransformPoint(world) - r.Center;
            return Mathf.Abs(d.x) <= r.Half.x + Margin / Mathf.Max(1e-3f, Mathf.Abs(s.x))
                && Mathf.Abs(d.y) <= r.Half.y + Margin / Mathf.Max(1e-3f, Mathf.Abs(s.y))
                && Mathf.Abs(d.z) <= r.Half.z + Margin / Mathf.Max(1e-3f, Mathf.Abs(s.z));
        }

        internal static Bounds Box(Ride r)
        {
            if (r.Space == null) return new Bounds(r.Anim != null ? r.Anim.transform.position : Vector3.zero, Vector3.zero);
            var t = r.Space;
            var c = t.TransformPoint(r.Center);
            var zb = new Bounds(c, Vector3.zero);
            for (int i = 0; i < 8; i++)
            {
                var corner = new Vector3((i & 1) != 0 ? r.Half.x : -r.Half.x, (i & 2) != 0 ? r.Half.y : -r.Half.y, (i & 4) != 0 ? r.Half.z : -r.Half.z);
                zb.Encapsulate(r.Unscaled ? c + t.rotation * corner : t.TransformPoint(r.Center + corner));
            }
            return zb;
        }

        private static List<string> Missing(Ride r)
        {
            var list = new List<RideMath.Rider>();
            foreach (var p in PlayerRegistry.All)
                if (p != null) list.Add(new RideMath.Rider(p.Name, p.Alive, p.IsLocal || p.TargetObject != null, Inside(r, p.Position)));
            return RideMath.Missing(list);
        }

        private static void Show(string text)
        {
            try { CL_UIManager.instance?.tipHeader?.ShowText(text); } catch { }
        }

        /// <summary>Host: may the ride leave now (started by <paramref name="who"/>)? Tells the starter who is missing.</summary>
        private static bool HostGate(Ride r, byte who, string what)
        {
            if (r.Started) { Blocked++; return false; }   // it left already: a second start would replay the clip
            if (!r.Gated)
            {
                Accepted++;
                CtLog.Info($"[Rides] {r} is not boarded (no gate): {what} by #{who} accepted");
                return true;
            }
            var missing = Missing(r);
            if (missing.Count > 0)
            {
                Refused++;
                string text = RideMath.WaitText(r.Label, missing);
                CtLog.Info($"[Rides] {r}: {what} by #{who} refused: {text}");
                if (Time.time >= r.NextWaitMsg)
                {
                    r.NextWaitMsg = Time.time + 1f;
                    if (who == Net.LocalPeer) Show(text); else Net.Send(new HatchWaitMsg { Text = text }, Target.ToPeer(who));
                }
                return false;
            }
            Accepted++;
            CtLog.Info($"[Rides] every living player is inside {r}: {what} by #{who} accepted");
            return true;
        }

        private static void MarkStarted(Ride r)
        {
            r.Started = true; r.StartedAt = Time.time;
            r.Triggered = false; r.Finished = false; r.AnimElapsed = 0f;
            if (r.Anim != null) r.BaseSpeed = r.Anim.speed > 0f ? r.Anim.speed : 1f;
        }

        // ---------------- start timers (UT_Timer.Play prefix) ----------------

        internal static bool IsStartTimer(UT_Timer t) => t != null && _byTimer.ContainsKey(t.GetInstanceID());

        /// <summary>UT_Timer.Play prefix. True = run vanilla.</summary>
        internal static bool BeforeTimerPlay(UT_Timer t)
        {
            if (!Net.Active || t == null || !_byTimer.TryGetValue(t.GetInstanceID(), out var r)) return true;
            if (_hostStart) return true;
            if (Net.IsClient)
            {
                if (Net.Suppressed)
                {
                    // the host's start (RideGoMsg) or a host-accepted button press replayed here: once per ride
                    if (r.Started) { Blocked++; return false; }
                    MarkStarted(r);
                    CtLog.Info($"[Rides] {r} starts here (host start, timer '{t.name}')");
                    return true;
                }
                // a local chain (cable hit, perk timer...): whether the ride leaves is the host's decision
                if (r.Started) { Blocked++; return false; }
                var local = PlayerRegistry.Local;
                if (local != null && !local.Alive) { Blocked++; return false; }
                if (Time.time >= r.NextRequest)
                {
                    r.NextRequest = Time.time + 0.5f;
                    Requests++;
                    Net.Send(new RideRequestMsg { Ride = r.Id, Timer = IdOf(t) }, Target.Host);
                    CtLog.Info($"[Rides] {r}: start timer '{t.name}' ran here: asked the host");
                }
                return false;
            }
            if (!HostGate(r, Net.LocalPeer, $"start timer '{t.name}'")) return false;
            HostStarted(r, t);
            return true;
        }

        private static void HostStarted(Ride r, UT_Timer t)
        {
            MarkStarted(r);
            Gos++;
            Net.Send(new RideGoMsg { Ride = r.Id, Timer = t != null ? IdOf(t) : NetId.None }, Target.Others);
            CtLog.Info($"[Rides] {r} starts (timer '{(t != null ? t.name : "-")}'), sent to everybody");
            r.NextSync = Time.time + 1f;
        }

        private static void OnRequest(RideRequestMsg m, MessageContext ctx)
        {
            if (!Net.IsHost || ctx.IsLocal || !_byId.TryGetValue(m.Ride, out var r)) return;
            var sender = PlayerRegistry.Get(ctx.Sender);
            if (sender == null || !sender.Alive) return;
            var t = InteractScope.Resolve<UT_Timer>(m.Timer);
            if (t == null || !r.Timers.Contains(t)) return;
            if (!InteractScope.InRange(ctx.Sender, r.Anim.transform.position, 120f)) { Refused++; return; }
            if (!HostGate(r, ctx.Sender, $"start timer '{t.name}'")) return;
            HostStarted(r, t);
            _hostStart = true;
            try { t.Play(false); } catch (Exception e) { CtLog.Warn("[Rides] start: " + e.Message); } finally { _hostStart = false; }
        }

        // ---------------- start buttons (through Lifts' button hooks) ----------------

        public static bool IsRideButton(CL_Button b) => b != null && _byButton.ContainsKey(b.GetInstanceID());

        /// <summary>CL_Button.Interact prefix for a ride's start button (called by Lifts.BeforePress). True = run vanilla.</summary>
        internal static bool BeforePress(CL_Button b)
        {
            if (!Net.Active || b == null || !_byButton.TryGetValue(b.GetInstanceID(), out var r)) return true;
            if (Net.Suppressed) { b.active = true; return true; }   // host-accepted press replayed here
            if (Net.IsClient)
            {
                Requests++;   // never mirrored: the host decides
                Net.Send(new ButtonPress { Id = IdOf(b) }, Target.Host);
                return false;
            }
            if (!HostGate(r, Net.LocalPeer, $"button '{b.name}'")) return false;
            b.active = true;   // the vanilla zone trigger enables it for the host's own player only
            if (r.Timers.Count == 0) HostStarted(r, null);
            return true;
        }

        /// <summary>Host: a client's press of a ride's start button (Clickables.HostPress through Lifts.HostMayPress).</summary>
        internal static bool HostMayPress(CL_Button b, byte sender)
        {
            if (b == null || !_byButton.TryGetValue(b.GetInstanceID(), out var r)) return true;
            if (!HostGate(r, sender, $"button '{b.name}'")) return false;
            b.active = true;
            if (r.Timers.Count == 0) HostStarted(r, null);
            return true;
        }

        private static NetId IdOf(Component c) => StaticIds.TryGet(c.transform, out var id) ? id : NetId.None;

        // ============================== client: start + timeline ==============================

        private static void OnGo(RideGoMsg m, MessageContext ctx)
        {
            if (Net.IsHost || !ctx.FromHost) return;
            if (ZoneRides.TryApplyGo(m.Ride)) return;   // a zone-started ride (ZoneRides)
            if (!_byId.TryGetValue(m.Ride, out var r)) { Keep(m.Ride, m.Timer, default, false); return; }
            ApplyGo(r, m.Timer);
        }

        private static void ApplyGo(Ride r, NetId timerId)
        {
            if (r.Started) return;
            var t = timerId.IsNone ? null : InteractScope.Resolve<UT_Timer>(timerId);
            if (t == null && r.Timers.Count > 0) t = r.Timers[0];
            GosApplied++;
            if (t == null) { MarkStarted(r); CtLog.Info($"[Rides] {r} started by the host (button press relayed)"); return; }
            using (InteractScope.Apply())
            {
                try
                {
                    t.Play(true);
                }
                catch (Exception e) { CtLog.Warn("[Rides] go: " + e.Message); }
            }
            if (!r.Started) MarkStarted(r);
        }

        private static void OnSync(RideSyncMsg m, MessageContext ctx)
        {
            if (Net.IsHost || !ctx.FromHost) return;
            if (!_byId.TryGetValue(m.Ride, out var r)) { Keep(m.Ride, m.Timer, m, true); return; }
            ApplySync(r, m);
        }

        private static void ApplySync(Ride r, RideSyncMsg m)
        {
            if (!r.Started) ApplyGo(r, m.Timer);
            r.HostKnown = true; r.HostTriggered = m.Triggered; r.HostFinished = m.Finished; r.HostElapsed = m.Elapsed; r.HostAt = Time.time;
        }

        private static void Keep(NetId ride, NetId timer, RideSyncMsg sync, bool hasSync)
        {
            if (_pending.TryGetValue(ride, out var cur) && cur.hasSync && !hasSync) return;
            _pending[ride] = (timer, sync, hasSync);
            Pending++;
        }

        private static void ApplyPending()
        {
            if (_pending.Count == 0) return;
            List<NetId> done = null;
            foreach (var kv in _pending)
            {
                if (!kv.Value.hasSync && ZoneRides.TryApplyGo(kv.Key)) { (done ?? (done = new List<NetId>())).Add(kv.Key); continue; }
                if (!_byId.TryGetValue(kv.Key, out var r)) continue;
                if (kv.Value.hasSync) ApplySync(r, kv.Value.sync); else ApplyGo(r, kv.Value.timer);
                (done ?? (done = new List<NetId>())).Add(kv.Key);
            }
            if (done != null) foreach (var id in done) _pending.Remove(id);
        }

        private static void OnQuery(RideQueryMsg m, MessageContext ctx)
        {
            if (!Net.IsHost || ctx.IsLocal) return;
            ushort key = NetId.LevelInstanceKey(m.Level);
            ZoneRides.OnQuery(m.Level, ctx.Sender);
            foreach (var r in _byId.Values)
                if (r.Started && r.Id.LevelInstance == key)
                {
                    Net.Send(MakeSync(r), Target.ToPeer(ctx.Sender), Delivery.Reliable);
                    CtLog.Info($"[Rides] {r}: state sent to #{ctx.Sender} (level {m.Level} loaded there; elapsed {r.AnimElapsed:0.0}s, finished {r.Finished})");
                }
        }

        private static RideSyncMsg MakeSync(Ride r) => new RideSyncMsg
        {
            Ride = r.Id, Timer = r.Timers.Count > 0 ? IdOf(r.Timers[0]) : NetId.None, Triggered = r.Triggered, Finished = r.Finished, Elapsed = r.AnimElapsed,
        };

        // ============================== every frame ==============================

        /// <summary>Track the clip (both sides); host: progress reports; client: catch up with the host's clip.</summary>
        internal static void Tick()
        {
            if (!Net.Active || _byId.Count == 0) return;
            float dt = Time.deltaTime, now = Time.time;
            foreach (var r in _byId.Values)
            {
                var a = r.Anim;
                if (a == null || !a.isActiveAndEnabled || a.runtimeAnimatorController == null) continue;
                var st = a.GetCurrentAnimatorStateInfo(0);
                bool trans = a.IsInTransition(0);
                if (!r.Started)
                {
                    if (!trans) { r.IdleHash = st.fullPathHash; r.IdleKnown = true; }
                    continue;
                }
                // idle unknown (the host's start arrived with the level: late joiner): the idle loops, the ride clip does not
                if (!r.Triggered && (trans || (r.IdleKnown ? st.fullPathHash != r.IdleHash : !st.loop)))
                {
                    r.Triggered = true;
                    if (!r.IdleKnown && !trans) r.AnimElapsed = Mathf.Clamp01(st.normalizedTime) * st.length;
                    CtLog.Info($"[Rides] {r} clip running here ({now - r.StartedAt:0.0}s after the start{(r.IdleKnown ? "" : $", idle unknown, clip at {r.AnimElapsed:0.0}s")})");
                }
                if (r.Triggered && !r.Finished)
                {
                    r.AnimElapsed += dt * (a.speed / Mathf.Max(0.01f, r.BaseSpeed));
                    if (!trans && !st.loop && st.normalizedTime >= 1f && st.fullPathHash != r.IdleHash)
                    {
                        r.Finished = true;
                        CtLog.Info($"[Rides] {r} finished here after {r.AnimElapsed:0.0}s of clip");
                        if (Net.IsHost) { Syncs++; Net.Send(MakeSync(r), Target.Others, Delivery.Reliable); }
                    }
                }
                if (Net.IsHost)
                {
                    if (!r.Finished && now >= r.NextSync)
                    {
                        r.NextSync = now + 1f;
                        Syncs++;
                        Net.Send(MakeSync(r), Target.Others, Delivery.Unreliable);
                    }
                    continue;
                }
                // client: a host that is far ahead (late join) also hurries the start timer
                if (!r.HostKnown) continue;
                float host = RideMath.HostElapsedNow(r.HostElapsed, now - r.HostAt, r.HostFinished);
                if (!r.Triggered)
                {
                    if (r.HostTriggered && host > RideMath.FastForwardLag)
                        foreach (var t in r.Timers) if (t != null && TimerRunning(t) && TimerCur(t) > 0f) TimerCur(t) = 0f;
                    continue;
                }
                float speed = RideMath.CatchUpSpeed(host, r.AnimElapsed, r.HostFinished, r.Finished);
                if (Mathf.Abs(speed - r.Speed) > 0.01f)
                {
                    if ((speed >= RideMath.FastForwardSpeed) != (r.Speed >= RideMath.FastForwardSpeed))
                        CtLog.Info($"[Rides] {r}: {(speed >= RideMath.FastForwardSpeed ? "fast-forward" : "back to normal speed")} (host {host:0.0}s, here {r.AnimElapsed:0.0}s)");
                    r.Speed = speed;
                    a.speed = r.BaseSpeed * speed;
                }
            }
        }

        public static string Describe()
        {
            var sb = new StringBuilder($"rides={_byId.Count} accepted={Accepted} refused={Refused} requests={Requests} blocked={Blocked} gos={Gos}/{GosApplied} syncs={Syncs} queries={Queries} pending={_pending.Count}");
            foreach (var r in _byId.Values)
                sb.Append($"; {r.Label} {r.Name} started={r.Started} trig={r.Triggered} fin={r.Finished} t={r.AnimElapsed:0.0} host={(r.HostKnown ? r.HostElapsed.ToString("0.0") : "-")} x{r.Speed:0.0}");
            if (ZoneRides.AnyRides) sb.Append(" | ").Append(ZoneRides.Describe());
            return sb.ToString();
        }

        // ============================== dev ==============================

        private static Ride Nearest(Vector3 p)
        {
            Ride best = null; float bd = float.MaxValue;
            foreach (var r in _byId.Values)
            {
                if (r.Anim == null) continue;
                float d = (Box(r).center - p).sqrMagnitude;
                if (d < bd) { bd = d; best = r; }
            }
            return best;
        }

        /// <summary>Dev (tpride [m]): into the nearest ride's volume (its floor), or m metres beside it.</summary>
        public static string DevGo(ENT_Player player, float beside, float along)
        {
            var r = Nearest(player.transform.position);
            if (r == null) return "no ride";
            var b = Box(r);
            var pos = r.Space != null ? r.Space.TransformPoint(r.Center) : b.center;
            if (r.VolumeKind.StartsWith("cab")) pos = r.Space.TransformPoint(r.MeshCenter);   // inside the cab, not on its roof
            pos += (r.Space != null ? r.Space.right : Vector3.right) * along;
            if (beside > 0f) pos += Vector3.right * (b.extents.x + beside);
            player.Teleport(pos);
            return $"teleported {(beside > 0f ? beside + " m beside" : "into")} {r} at {pos} (volume {r.VolumeKind} box {b.center}/{b.size})";
        }

        /// <summary>Dev (ridestart): start the nearest ride as the local player: press its button, else hit its trigger.</summary>
        public static string DevStart(ENT_Player player)
        {
            var r = Nearest(player.transform.position);
            if (r == null) return "no ride";
            foreach (var b in r.Buttons)
                if (b != null && b.gameObject.activeInHierarchy)
                {
                    b.Interact(Clickable.InteractionInfo.CreateNewInfo(player));
                    return $"pressed '{b.name}' of {r}";
                }
            // a damage-started timer (Nest cable): hit the UT_Damage whose DamageEvent plays it, as the local player
            foreach (var d in r.Anim.transform.root.GetComponentsInChildren<UT_Damage>(true))
            {
                if (d == null || d.DamageEvent == null) continue;
                for (int i = 0; i < d.DamageEvent.GetPersistentEventCount(); i++)
                    if (d.DamageEvent.GetPersistentTarget(i) is UT_Timer t && r.Timers.Contains(t))
                    {
                        var info = Damageable.DamageInfo.CreateDamageInfo(1f);
                        info.sourceEntity = player;
                        info.position = d.transform.position;
                        d.Damage(info);
                        return $"hit '{d.name}' (starts timer '{t.name}') of {r}";
                    }
            }
            return $"{r} has no start button or damage trigger";
        }

        public static string DevInfo()
        {
            var sb = new StringBuilder(Describe());
            foreach (var r in _byId.Values)
            {
                var a = r.Anim;
                var b = Box(r);
                sb.Append($"\n  {r} volume {r.VolumeKind} box {b.center}/{b.size} anim pos {(a != null ? a.transform.position.ToString() : "-")} speed {(a != null ? a.speed : 0f):0.00}");
                if (a != null && a.isActiveAndEnabled && a.runtimeAnimatorController != null)
                {
                    var st = a.GetCurrentAnimatorStateInfo(0);
                    sb.Append($" state {st.fullPathHash} (idle {r.IdleHash}) nt {st.normalizedTime:0.00} len {st.length:0.0} loop {st.loop} trans {a.IsInTransition(0)}");
                }
                var cab = CabOf(a != null ? a.transform : null);
                if (cab != null) sb.Append($" cab y {cab.position.y:0.00}");
                foreach (var t in r.Timers) if (t != null) sb.Append($"\n    timer '{t.name}' running {TimerRunning(t)} cur {TimerCur(t):0.0}/{t.time:0.0}");
                foreach (var bt in r.Buttons) if (bt != null) sb.Append($"\n    button '{bt.name}' active {bt.active} canInteract {SafeCan(bt)} pos {bt.transform.position}");
                foreach (var p in PlayerRegistry.All) if (p != null) sb.Append($"\n    player {p} pos {p.Position} inside={Inside(r, p.Position)}");
            }
            if (ZoneRides.AnyRides) sb.Append('\n').Append(ZoneRides.DevInfo());
            return sb.ToString();
        }

        private static bool SafeCan(CL_Button b) { try { return b.CanInteract(); } catch { return false; } }

        internal static string PathOf(Transform t, Transform root)
        {
            if (t == null) return "";
            string s = t.name;
            for (var p = t.parent; p != null && p != root && p.GetComponent<M_Level>() == null; p = p.parent) s = p.name + "/" + s;
            return s;
        }

        /// <summary>Dev (ridescan): every level prefab's carrier animators and their starters -> ct-logs/ridescan.txt.</summary>
        public static string Scan(IEnumerable<M_Level> levels, string file)
        {
            var sb = new StringBuilder();
            int n = 0, lv = 0;
            foreach (var lvl in levels)
            {
                lv++;
                Dictionary<Animator, (string label, List<UT_Timer> timers, List<CL_Button> buttons, List<string> other)> found;
                try { found = Find(lvl.transform); } catch (Exception e) { sb.Append($"ERR {lvl.name}: {e.Message}\n"); continue; }
                foreach (var kv in found)
                {
                    n++;
                    var a = kv.Key;
                    sb.Append($"RIDE {lvl.name} :: {PathOf(a.transform, lvl.transform)} ({kv.Value.label})");
                    var cab = CabOf(a.transform);
                    var sp = a.GetComponentInChildren<UT_SoftParentZone>(true);
                    sb.Append($" softParent={(sp != null ? sp.name : "-")} cab={(cab != null ? cab.name : "-")}\n");
                    foreach (var t in kv.Value.timers) sb.Append($"  start timer {PathOf(t.transform, lvl.transform)} time={t.time}\n");
                    foreach (var b in kv.Value.buttons) sb.Append($"  start button {PathOf(b.transform, lvl.transform)} active={b.active} maxPresses={b.maxPresses}\n");
                    foreach (var o in kv.Value.other) sb.Append("  " + o + "\n");
                }
                // zone-started rides (ZoneRides)
                foreach (var tz in lvl.GetComponentsInChildren<UT_TriggerZone>(true))
                    if (ZoneRides.Classify(tz, out var zr, out var zd, out var za))
                    {
                        n++;
                        sb.Append($"ZONE RIDE {lvl.name} :: zone {PathOf(tz.transform, lvl.transform)} rule {zr} -> {(zd != null ? "door " + PathOf(zd.transform, lvl.transform) : "animator " + PathOf(za.transform, lvl.transform))}\n");
                    }
                // audit: vehicle-like animators that chains drive but that carry nobody (no soft-parent zone, no cab)
                var named = new HashSet<string>();
                foreach (var c in lvl.GetComponentsInChildren<MonoBehaviour>(true))
                {
                    if (c == null) continue;
                    foreach (var (field, ev) in Events(c))
                        Walk(ev, 0, c as UT_Timer, new HashSet<object>(), (a, t, call) =>
                        {
                            if (IsCarrier(a, out _) || !Regex.IsMatch(a.name, "elevator|lift|tram|cart|gondola|train|vehicle|car$", RegexOptions.IgnoreCase)) return;
                            if (named.Add($"{PathOf(a.transform, lvl.transform)} <- {c.GetType().Name} '{PathOf(c.transform, lvl.transform)}'.{field} {call}"))
                                sb.Append($"NOT A RIDE {lvl.name} :: {PathOf(a.transform, lvl.transform)} <- {c.GetType().Name} '{PathOf(c.transform, lvl.transform)}'.{field} {call}\n");
                        });
                }
            }
            sb.Insert(0, $"ridescan: {n} carrier animators in {lv} level prefabs\n");
            System.IO.File.WriteAllText(file, sb.ToString());
            return $"{n} rides in {lv} levels -> {file}";
        }
    }

    /// <summary>Client → host: a ride's start timer ran on my machine (cable hit, perk timer): start it if everybody is in.</summary>
    [NetMessage(MsgIds.InteractBase + 14, RateLimit = 10)]
    public struct RideRequestMsg : INetMessage
    {
        public NetId Ride; public NetId Timer;
        public void Write(BitWriter w) { Ride.Write(w); Timer.Write(w); }
        public void Read(BitReader r) { Ride = NetId.Read(r); Timer = NetId.Read(r); }
    }

    /// <summary>Host → clients: the ride left; run its start timer (once).</summary>
    [NetMessage(MsgIds.InteractBase + 15, HostOnly = true)]
    public struct RideGoMsg : INetMessage
    {
        public NetId Ride; public NetId Timer;
        public void Write(BitWriter w) { Ride.Write(w); Timer.Write(w); }
        public void Read(BitReader r) { Ride = NetId.Read(r); Timer = NetId.Read(r); }
    }

    /// <summary>Host → clients: the ride's clip progress (1 Hz while running, at the end, and on a level query).</summary>
    [NetMessage(MsgIds.InteractBase + 16, HostOnly = true, RateLimit = 60)]
    public struct RideSyncMsg : INetMessage
    {
        public NetId Ride; public NetId Timer; public bool Triggered; public bool Finished; public float Elapsed;
        public void Write(BitWriter w) { Ride.Write(w); Timer.Write(w); w.WriteBool(Triggered); w.WriteBool(Finished); w.WriteFloat(Elapsed); }
        public void Read(BitReader r) { Ride = NetId.Read(r); Timer = NetId.Read(r); Triggered = r.ReadBool(); Finished = r.ReadBool(); Elapsed = r.ReadFloat(); }
    }

    /// <summary>Client → host: this level was indexed here; send the state of its rides that already left.</summary>
    [NetMessage(MsgIds.InteractBase + 17, RateLimit = 30)]
    public struct RideQueryMsg : INetMessage
    {
        public ushort Level;
        public void Write(BitWriter w) => w.WriteUShort(Level);
        public void Read(BitReader r) => Level = r.ReadUShort();
    }

    [HarmonyPatch(typeof(UT_Timer), nameof(UT_Timer.Play))]
    internal static class Patch_UT_Timer_Play
    {
        private static bool Prefix(UT_Timer __instance) => Rides.BeforeTimerPlay(__instance);
    }

    public sealed class RidesModule : CtModule
    {
        public override string Name => "Rides";
        public override int Order => 36;

        public override void Init()
        {
            Rides.Init();
            StaticIds.LevelIndexed += (lvl, root) => { try { Rides.OnLevelIndexed(lvl, root); } catch (Exception e) { CtLog.Warn("[Rides] " + e.Message); } };
            StaticIds.LevelForgotten += Rides.OnLevelForgotten;
        }

        public override void Update()
        {
            try { Rides.Tick(); } catch (Exception e) { CtLog.Warn("[Rides] tick: " + e.Message); }
            try { ZoneRides.Tick(); } catch (Exception e) { CtLog.Warn("[Rides] zone tick: " + e.Message); }
        }

        public override void OnSceneLoaded(string sceneName)
        {
            Rides.Reset();
            // a level can be indexed before the scene-load callback (level 1, level tester): rescan those
            if (!Net.Active) return;
            foreach (var kv in LevelSpace.Levels)
                if (kv.Value != null && StaticIds.IsIndexed(kv.Key)) Rides.OnLevelIndexed(kv.Key, kv.Value);
        }

        public override void OnSessionStarted() => Rides.Reset();
        public override void OnSessionEnded(string reason) => Rides.Reset();
    }
}
