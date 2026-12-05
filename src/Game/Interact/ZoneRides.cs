using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Events;

namespace ClimbTogether.Game.Interact
{
    /// <summary>
    /// Rides started by a run-once player trigger zone. Vanilla fires such a zone on each machine for its own local
    /// player only, so the ride left on the machine of whoever walked in first and on the others only when (if) they
    /// walked in themselves. Two in the campaign (docs/STATUS.md "Shaft→Pier service elevator and Nest Akiravator"):
    /// <list type="bullet">
    /// <item><b>Aboard</b>: the zone opens a <c>UT_Door</c> that carries a soft-parent zone (<c>M5_Nest_EndEscape_01</c>
    /// <c>L_Akiravator_01</c>, "Trigger -Elevator": the cab drops ~110 m at 20 m/s and the end-escape death wall starts). It leaves
    /// once every living player is inside the soft-parent zone.</item>
    /// <item><b>Past</b>: the zone, beyond an elevator, drops it (<c>M3_Habitation_Shaft_To_Pier</c> "Service Elevator",
    /// "Trigger-ElevatorFall": the players climb through the stuck service elevator; once one is past it, it falls down the
    /// shaft and a blocker closes the shaft). It falls once every living player is in the zone or beyond it, so it never
    /// falls on a teammate still climbing through. Its cut-brakes buttons (<c>Prop_Button_04</c>/<c>.01</c> → Brake Counter →
    /// "Fall") stay ordinary replicated presses, the same on every machine.</item>
    /// </list>
    /// <para>The zone is held on every machine (<c>hasRun</c> set when its level is indexed, so neither vanilla nor
    /// ZoneRelay fires it). The host watches the player positions; once the rule is met it fires the zone chain and sends
    /// <see cref="RideGoMsg"/> (the zone's id), and every client fires its own copy of the chain. While the ride waits,
    /// the players who are already aboard / past see who it waits for. Late joiners get the start through
    /// <see cref="RideQueryMsg"/>.</para>
    /// </summary>
    public static class ZoneRides
    {
        internal enum Rule { Aboard, Past }

        internal sealed class ZoneRide
        {
            public NetId Id;
            public UT_TriggerZone Zone;
            public Collider ZoneCol;
            public Rule Rule;
            public string Label;
            public Animator Anim;
            public UT_Door Door;
            // Aboard: the soft-parent zone (world extents, rotated)
            public UT_SoftParentZone Carrier;
            // Past: ride centre, horizontal ride → zone direction, zone near face along it
            public Vector3 From, Dir; public float Near;
            // cut-brakes counters that also start the ride (UT_Counter, its count field, the count that drops it)
            public readonly List<(Component counter, float at)> Counters = new List<(Component, float)>();
            public bool Departed, Armed;
            public string LastMissing = "";
            public float NextCheck, NextToast;
            public string Name => Anim != null ? Anim.name : Door != null ? Door.name : Zone != null ? Zone.name : "?";
            public override string ToString() => $"{Label} '{Name}' (zone '{(Zone != null ? Zone.name : "?")}' {Id})";
        }

        private static readonly Dictionary<NetId, ZoneRide> _byId = new Dictionary<NetId, ZoneRide>();
        private static readonly AccessTools.FieldRef<UT_TriggerZone, bool> HasRun = AccessTools.FieldRefAccess<UT_TriggerZone, bool>("hasRun");

        public static int Held, Departures, Toasts, GosApplied;
        public const float Margin = 0.75f;

        public static bool Has(NetId id) => _byId.ContainsKey(id);
        public static bool AnyRides => _byId.Count > 0;
        public static bool AnyIn(ushort level)
        {
            ushort key = NetId.LevelInstanceKey(level);
            foreach (var id in _byId.Keys) if (id.LevelInstance == key) return true;
            return false;
        }

        /// <summary>Release every hold that did not fire (vanilla takes over again until the level is indexed anew).</summary>
        public static void Reset()
        {
            foreach (var r in _byId.Values) if (!r.Departed && r.Zone != null) HasRun(r.Zone) = false;
            _byId.Clear();
        }

        // ============================== detection ==============================

        private static bool TargetsPlayers(string[] tags)
        {
            if (tags == null) return false;
            foreach (var t in tags) if (t == "Player") return true;
            return false;
        }

        /// <summary>Is this zone a ride start? (rule, the door / animator it starts)</summary>
        internal static bool Classify(UT_TriggerZone tz, out Rule rule, out UT_Door door, out Animator anim)
        {
            rule = Rule.Aboard; door = null; anim = null;
            if (tz == null || !tz.runOnce || !TargetsPlayers(tz.entityTags) || tz.onEnter == null) return false;
            for (int i = 0; i < tz.onEnter.GetPersistentEventCount(); i++)
            {
                var target = tz.onEnter.GetPersistentTarget(i);
                string m = tz.onEnter.GetPersistentMethodName(i);
                if (target is UT_Door d && m == "Open" && d.GetComponentInChildren<UT_SoftParentZone>(true) != null)
                {
                    rule = Rule.Aboard; door = d; return true;
                }
                if (target is Animator a && m == "SetTrigger" && Regex.IsMatch(a.name, "elevator|lift|vator", RegexOptions.IgnoreCase))
                {
                    var col = tz.GetComponent<Collider>();
                    var rb = RendererBounds(a.transform);
                    if (col == null || rb.size == Vector3.zero || rb.Contains(ZoneBox(col).center)) continue;   // a zone in the cab: not a "past" zone
                    rule = Rule.Past; anim = a; return true;
                }
            }
            return false;
        }

        /// <summary>
        /// World box of a zone collider from its transform (Collider.bounds is empty until physics saw the moved level:
        /// a level indexed right after it was placed). Other collider shapes fall back to Collider.bounds.
        /// </summary>
        internal static Bounds ZoneBox(Collider col)
        {
            if (!(col is BoxCollider bc)) return col.bounds;
            var t = bc.transform;
            var b = new Bounds(t.TransformPoint(bc.center), Vector3.zero);
            for (int i = 0; i < 8; i++)
            {
                var h = bc.size * 0.5f;
                b.Encapsulate(t.TransformPoint(bc.center + new Vector3((i & 1) != 0 ? h.x : -h.x, (i & 2) != 0 ? h.y : -h.y, (i & 4) != 0 ? h.z : -h.z)));
            }
            return b;
        }

        private static Bounds RendererBounds(Transform root)
        {
            var b = new Bounds(); bool any = false;
            foreach (var r in root.GetComponentsInChildren<Renderer>(true))
            {
                if (r == null || r is ParticleSystemRenderer) continue;
                if (!any) { b = r.bounds; any = true; } else b.Encapsulate(r.bounds);
            }
            return b;
        }

        public static void OnLevelIndexed(ushort level, Transform root)
        {
            if (!Net.Active || root == null) return;
            foreach (var tz in root.GetComponentsInChildren<UT_TriggerZone>(true))
            {
                if (!Classify(tz, out var rule, out var door, out var anim)) continue;
                if (!StaticIds.TryGet(tz.transform, out var id) || !id.IsStatic) continue;
                if (_byId.ContainsKey(id)) continue;
                var r = new ZoneRide { Id = id, Zone = tz, ZoneCol = tz.GetComponent<Collider>(), Rule = rule, Door = door, Anim = anim };
                if (rule == Rule.Aboard)
                {
                    r.Carrier = door.GetComponentInChildren<UT_SoftParentZone>(true);
                    r.Label = "elevator";
                }
                else
                {
                    r.Label = Regex.IsMatch(anim.name, "service", RegexOptions.IgnoreCase) ? "service elevator" : "elevator";
                    var zc = ZoneBox(r.ZoneCol);
                    r.From = RendererBounds(anim.transform).center;
                    var d = zc.center - r.From; d.y = 0f;
                    r.Dir = d.sqrMagnitude > 1e-4f ? d.normalized : Vector3.forward;
                    r.Near = Vector3.Dot(zc.center - r.From, r.Dir) - (Mathf.Abs(r.Dir.x) * zc.extents.x + Mathf.Abs(r.Dir.z) * zc.extents.z);
                    FindCounters(r, root);
                }
                bool wasRun = HasRun(tz);
                r.Departed = wasRun;   // already fired here (saved state): nothing to hold
                if (!wasRun) { HasRun(tz) = true; Held++; }
                _byId[id] = r;
                CtLog.Info($"[Rides] level {level}: {r} rule {(rule == Rule.Aboard ? "aboard: everybody in '" + (r.Carrier != null ? r.Carrier.name : "?") + "'" : $"past: everybody at or beyond {r.Near:0.0} m along {r.Dir} from {r.From}")}{(wasRun ? " (already run here)" : ": zone held")}{(r.Counters.Count > 0 ? $", {r.Counters.Count} brake counter(s)" : "")}");
            }
        }

        /// <summary>UT_Counters whose count events SetTrigger the ride's animator (the cut-brakes buttons).</summary>
        private static void FindCounters(ZoneRide r, Transform root)
        {
            foreach (var c in root.GetComponentsInChildren<UT_Counter>(true))
            {
                if (c == null || !(AccessTools.Field(c.GetType(), "counterEvents")?.GetValue(c) is IList list)) continue;
                foreach (var e in list)
                {
                    if (e == null) continue;
                    var ev = AccessTools.Field(e.GetType(), "countEvent")?.GetValue(e) as UnityEventBase;
                    if (ev == null) continue;
                    for (int i = 0; i < ev.GetPersistentEventCount(); i++)
                        if (ev.GetPersistentTarget(i) == r.Anim && ev.GetPersistentMethodName(i) == "SetTrigger")
                        {
                            float at = ToFloat(AccessTools.Field(e.GetType(), "activateCount")?.GetValue(e), 1f);
                            r.Counters.Add((c, at));
                        }
                }
            }
        }

        private static float ToFloat(object o, float dflt)
        {
            try { return o != null ? Convert.ToSingle(o) : dflt; } catch { return dflt; }
        }

        private static float CountOf(Component c) => ToFloat(AccessTools.Field(c.GetType(), "count")?.GetValue(c), 0f);

        public static void OnLevelForgotten(ushort level)
        {
            ushort key = NetId.LevelInstanceKey(level);
            var rm = new List<NetId>();
            foreach (var id in _byId.Keys) if (id.LevelInstance == key) rm.Add(id);
            foreach (var id in rm) _byId.Remove(id);
        }

        // ============================== rules ==============================

        /// <summary>Aboard: in the carrier's soft-parent box (world extents, rotated). Past: at or beyond the zone.</summary>
        internal static bool Meets(ZoneRide r, Vector3 p)
        {
            if (r.Rule == Rule.Aboard)
            {
                var sp = r.Carrier;
                if (sp == null) return true;
                var w = Quaternion.Inverse(sp.transform.rotation) * (p - sp.transform.TransformPoint(sp.bounds.center));
                var h = sp.bounds.extents;
                return Mathf.Abs(w.x) <= h.x + Margin && Mathf.Abs(w.y) <= h.y + Margin && Mathf.Abs(w.z) <= h.z + Margin;
            }
            if (r.ZoneCol != null) { var zb = ZoneBox(r.ZoneCol); zb.Expand(Margin * 2f); if (zb.Contains(p)) return true; }
            return RideMath.IsPast(Vector3.Dot(p - r.From, r.Dir), r.Near, Margin);
        }

        /// <summary>Someone set it off: in the start zone (aboard) or past the ride.</summary>
        private static bool Arms(ZoneRide r, Vector3 p)
        {
            if (r.Rule == Rule.Past) return Meets(r, p);
            if (r.ZoneCol == null) return false;
            var b = ZoneBox(r.ZoneCol); b.Expand(Margin);
            return b.Contains(p);
        }

        private static string WaitText(ZoneRide r, List<string> missing) => r.Rule == Rule.Aboard
            ? RideMath.WaitText(r.Label, missing, "leave", "get in")
            : RideMath.WaitText(r.Label, missing, "fall", "get past it");

        // ============================== every frame ==============================

        internal static void Tick()
        {
            if (!Net.Active || _byId.Count == 0) return;
            float now = Time.time;
            foreach (var r in _byId.Values)
            {
                if (r.Departed || r.Zone == null) continue;
                // cut brakes (replicated presses, every machine): the ride left by its own chain
                foreach (var (c, at) in r.Counters)
                    if (c != null && CountOf(c) >= at)
                    {
                        r.Departed = true;
                        CtLog.Info($"[Rides] {r} left by its own chain here (counter '{c.name}' reached {at:0}): zone stays held");
                        break;
                    }
                if (r.Departed || !Net.IsHost || now < r.NextCheck) continue;
                r.NextCheck = now + 0.2f;
                bool armed = false;
                var riders = new List<RideMath.Rider>();
                var waiting = new List<NetPlayer>();
                foreach (var p in PlayerRegistry.All)
                {
                    if (p == null) continue;
                    bool known = p.IsLocal || p.TargetObject != null;
                    bool meets = known && Meets(r, p.Position);
                    if (p.Alive && known && Arms(r, p.Position)) armed = true;
                    if (p.Alive && meets) waiting.Add(p);
                    riders.Add(new RideMath.Rider(p.Name, p.Alive, known, meets));
                }
                if (!armed)
                {
                    if (r.Armed) { r.Armed = false; r.LastMissing = ""; CtLog.Info($"[Rides] {r}: nobody is there any more: still held"); }
                    continue;
                }
                r.Armed = true;
                var missing = RideMath.Missing(riders);
                if (missing.Count == 0) { Depart(r); continue; }
                string text = WaitText(r, missing);
                string key = string.Join(",", missing);
                if (key != r.LastMissing) { r.LastMissing = key; CtLog.Info($"[Rides] {r} refused: {text}"); }
                if (now >= r.NextToast)
                {
                    r.NextToast = now + 3f;
                    foreach (var p in waiting)
                    {
                        Toasts++;
                        if (p.IsLocal) Show(text); else Net.Send(new HatchWaitMsg { Text = text }, Target.ToPeer(p.Peer));
                    }
                }
            }
        }

        private static void Show(string text)
        {
            try { CL_UIManager.instance?.tipHeader?.ShowText(text); } catch { }
        }

        private static Transform Body()
        {
            var lp = ENT_Player.GetPlayer();
            return lp != null ? lp.transform : null;
        }

        private static void Depart(ZoneRide r)
        {
            r.Departed = true;
            Departures++;
            CtLog.Info($"[Rides] every living player is {(r.Rule == Rule.Aboard ? "aboard" : "past")} {r}: it leaves, sent to everybody");
            Fire(r);
            Net.Send(new RideGoMsg { Ride = r.Id, Timer = NetId.None }, Target.Others, Delivery.Reliable);
        }

        private static void Fire(ZoneRide r)
        {
            try
            {
                HasRun(r.Zone) = true;
                r.Zone.onEnter?.Invoke(Body() ?? r.Zone.transform);
            }
            catch (Exception e) { CtLog.Warn($"[Rides] {r} chain: {e.Message}"); }
        }

        /// <summary>Client: the host's start (RideGoMsg with a zone id). False: not a zone ride indexed here.</summary>
        public static bool TryApplyGo(NetId id)
        {
            if (!_byId.TryGetValue(id, out var r)) return false;
            if (r.Departed) return true;
            r.Departed = true;
            GosApplied++;
            CtLog.Info($"[Rides] {r} leaves here (host start)");
            using (InteractScope.Apply()) Fire(r);
            return true;
        }

        /// <summary>Host: a client indexed <paramref name="level"/>: the zone rides of it that already left.</summary>
        public static void OnQuery(ushort level, byte peer)
        {
            ushort key = NetId.LevelInstanceKey(level);
            foreach (var r in _byId.Values)
                if (r.Departed && r.Id.LevelInstance == key)
                {
                    Net.Send(new RideGoMsg { Ride = r.Id, Timer = NetId.None }, Target.ToPeer(peer), Delivery.Reliable);
                    CtLog.Info($"[Rides] {r}: start sent to #{peer} (level {level} loaded there)");
                }
        }

        public static string Describe()
        {
            var sb = new StringBuilder($"zone rides={_byId.Count} held={Held} departures={Departures} toasts={Toasts} gos={GosApplied}");
            foreach (var r in _byId.Values) sb.Append($"; {r.Label} {r.Name} departed={r.Departed} armed={r.Armed} hasRun={(r.Zone != null && HasRun(r.Zone))}");
            return sb.ToString();
        }

        /// <summary>Dev (tpzoneride [up]): to the centre of the nearest zone ride's start zone (+ up metres).</summary>
        public static string DevGo(ENT_Player player, float up)
        {
            ZoneRide best = null; float bd = float.MaxValue;
            foreach (var r in _byId.Values)
            {
                if (r.ZoneCol == null) continue;
                float d = (ZoneBox(r.ZoneCol).center - player.transform.position).sqrMagnitude;
                if (d < bd) { bd = d; best = r; }
            }
            if (best == null) return "no zone ride";
            var pos = ZoneBox(best.ZoneCol).center + Vector3.up * up;
            player.Teleport(pos);
            return $"teleported into the start zone of {best} at {pos}";
        }

        public static string DevInfo()
        {
            var sb = new StringBuilder(Describe());
            foreach (var r in _byId.Values)
            {
                sb.Append($"\n  {r} rule {r.Rule}{(r.ZoneCol != null ? " zone " + ZoneBox(r.ZoneCol).ToString() : "")}");
                if (r.Carrier != null) sb.Append($" carrier '{r.Carrier.name}' at {r.Carrier.transform.TransformPoint(r.Carrier.bounds.center)} extents {r.Carrier.bounds.extents}");
                if (r.Anim != null) sb.Append($" anim '{r.Anim.name}' at {r.Anim.transform.position}");
                if (r.Door != null) sb.Append($" door '{r.Door.name}' at {r.Door.transform.position} open={r.Door.IsOpen()}");
                foreach (var (c, at) in r.Counters) if (c != null) sb.Append($" counter '{c.name}' {CountOf(c):0}/{at:0}");
                foreach (var p in PlayerRegistry.All)
                    if (p != null) sb.Append($"\n    player {p.Name}#{p.Peer}{(p.IsLocal ? "(local)" : "")}{(p.Alive ? "" : "(dead)")} pos {p.Position} {(r.Rule == Rule.Aboard ? "aboard" : "past")}={Meets(r, p.Position)} arms={Arms(r, p.Position)}");
            }
            return sb.ToString();
        }
    }
}
