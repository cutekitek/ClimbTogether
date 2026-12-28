using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Events;

namespace ClimbTogether.Game.Interact
{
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
            public UT_SoftParentZone Carrier;
            public Vector3 FromLocal, FromWorld, Dir; public float Near;
            public Vector3 From
            {
                get => Zone != null ? Zone.transform.TransformPoint(FromLocal) : FromWorld;
                set { FromWorld = value; if (Zone != null) FromLocal = Zone.transform.InverseTransformPoint(value); }
            }
            public readonly List<(Component counter, float at)> Counters = new List<(Component, float)>();
            public bool Departed, Armed, Braked;
            public string LastMissing = "";
            public float NextCheck, NextToast, NextCounter;
            public string Name => Anim != null ? Anim.name : Door != null ? Door.name : Zone != null ? Zone.name : "?";
            public override string ToString() => $"{Label} '{Name}' (zone '{(Zone != null ? Zone.name : "?")}' {Id})";
        }

        private static readonly Dictionary<NetId, ZoneRide> _byId = new Dictionary<NetId, ZoneRide>();
        private static readonly Dictionary<int, ZoneRide> _brakes = new Dictionary<int, ZoneRide>();

        public static int Held, Departures, Toasts, GosApplied;
        public const float Margin = 0.75f;
        public const float PastBelow = 3f;
        public const float ArmAbove = 15f;
        public const float ArmReach = 30f;
        public const float BrakeDeck = 2f;

        public static bool Has(NetId id) => _byId.ContainsKey(id);
        public static bool AnyRides => _byId.Count > 0;
        public static bool AnyIn(ushort level)
        {
            ushort key = NetId.LevelInstanceKey(level);
            foreach (var id in _byId.Keys) if (id.LevelInstance == key) return true;
            return false;
        }

        public static void Reset()
        {
            foreach (var r in _byId.Values) Release(r);
            _byId.Clear();
            _brakes.Clear();
        }

        private static void Release(ZoneRide r)
        {
            if (!r.Departed && r.Zone != null) GameFields.TriggerZoneHasRun(r.Zone) = false;
        }


        internal static bool Classify(UT_TriggerZone tz, out Rule rule, out UT_Door door, out Animator anim)
        {
            rule = Rule.Aboard; door = null; anim = null;
            if (tz == null || !tz.runOnce || !ZoneRelay.TargetsPlayers(tz.entityTags) || tz.onEnter == null) return false;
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
                    if (col == null || rb.size == Vector3.zero || rb.Contains(ZoneBox(col).center)) continue;
                    rule = Rule.Past; anim = a; return true;
                }
            }
            return false;
        }

        internal static Bounds ZoneBox(Collider col)
        {
            if (!(col is BoxCollider bc)) return col.bounds;
            return BoxCorners.World(bc.transform, bc.center, bc.size * 0.5f);
        }

        private static bool InZone(Collider col, Vector3 p, float margin)
        {
            if (!(col is BoxCollider bc)) { var b = col.bounds; b.Expand(margin * 2f); return b.Contains(p); }
            var t = bc.transform;
            var d = p - t.TransformPoint(bc.center);
            var half = Vector3.Scale(bc.size, t.lossyScale) * 0.5f;
            return Mathf.Abs(Vector3.Dot(d, t.right)) <= Mathf.Abs(half.x) + margin
                && Mathf.Abs(Vector3.Dot(d, t.up)) <= Mathf.Abs(half.y) + margin
                && Mathf.Abs(Vector3.Dot(d, t.forward)) <= Mathf.Abs(half.z) + margin;
        }

        private static float NearFace(Collider col, Vector3 from, Vector3 dir)
        {
            if (!(col is BoxCollider bc))
            {
                var e = col.bounds.extents;
                return Vector3.Dot(col.bounds.center - from, dir) - (Mathf.Abs(dir.x) * e.x + Mathf.Abs(dir.y) * e.y + Mathf.Abs(dir.z) * e.z);
            }
            float near = float.MaxValue;
            for (int i = 0; i < 8; i++)
                near = Mathf.Min(near, Vector3.Dot(bc.transform.TransformPoint(bc.center + BoxCorners.Offset(bc.size * 0.5f, i)) - from, dir));
            return near;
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
                    r.Near = NearFace(r.ZoneCol, r.From, r.Dir);
                    FindCounters(r, root);
                    FindBrakes(r, root);
                }
                bool wasRun = GameFields.TriggerZoneHasRun(tz);
                r.Departed = wasRun;
                if (!wasRun) { GameFields.TriggerZoneHasRun(tz) = true; Held++; }
                _byId[id] = r;
                CtLog.Info($"[Rides] level {level}: {r} rule {(rule == Rule.Aboard ? "aboard: everybody in '" + (r.Carrier != null ? r.Carrier.name : "?") + "'" : $"past: everybody at or beyond {r.Near:0.0} m along {r.Dir} from {r.From}")}{(wasRun ? " (already run here)" : ": zone held")}{(r.Counters.Count > 0 ? $", {r.Counters.Count} brake counter(s), {_brakes.Values.Count(x => x == r)} brake button(s)" : "")}");
            }
        }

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

        private static void FindBrakes(ZoneRide r, Transform root)
        {
            if (r.Counters.Count == 0) return;
            foreach (var b in root.GetComponentsInChildren<CL_Button>(true))
            {
                if (b.activeEvent == null) continue;
                for (int i = 0; i < b.activeEvent.GetPersistentEventCount(); i++)
                {
                    var target = b.activeEvent.GetPersistentTarget(i);
                    if (target != null && r.Counters.Exists(c => c.counter == target)) _brakes[b.GetInstanceID()] = r;
                }
            }
        }

        public static bool IsBrake(CL_Button b) => b != null && _brakes.ContainsKey(b.GetInstanceID());

        internal static bool BeforeBrake(CL_Button b)
        {
            if (Net.Suppressed) return true;
            if (Net.IsHost) return HostMayBrake(b, Net.LocalPeer);
            if (StaticIds.TryGet(b.transform, out var id)) Net.Send(new ButtonPress { Id = id }, Target.Host);
            return false;
        }

        internal static bool HostMayBrake(CL_Button b, byte sender)
        {
            var r = _brakes[b.GetInstanceID()];
            if (r.Departed || r.Braked) return true;
            float deck = b.transform.position.y - BrakeDeck;
            var riders = new List<RideMath.Rider>();
            foreach (var p in PlayerRegistry.InRun)
                if (p != null) riders.Add(new RideMath.Rider(p.Name, p.Alive, p.IsLocal || p.TargetObject != null, p.Position.y >= deck || Meets(r, p.Position)));
            var missing = RideMath.Missing(riders);
            if (missing.Count == 0)
            {
                CtLog.Info($"[Rides] {r}: every living player is up on the roof: brake '{b.name}' released by #{sender}");
                return true;
            }
            string text = RideMath.WaitText("elevator brake", missing, "release", "climb up");
            CtLog.Info($"[Rides] {r}: brake '{b.name}' pressed by #{sender} refused: {text}");
            if (sender == Net.LocalPeer) TipText.Show(text); else Net.Send(new HatchWaitMsg { Text = text }, Target.ToPeer(sender));
            return false;
        }

        private static float ToFloat(object o, float dflt)
        {
            try { return o != null ? Convert.ToSingle(o) : dflt; } catch { return dflt; }
        }

        private static readonly Dictionary<Type, System.Reflection.FieldInfo> _countField = new Dictionary<Type, System.Reflection.FieldInfo>();

        private static float CountOf(Component c)
        {
            var t = c.GetType();
            if (!_countField.TryGetValue(t, out var f)) _countField[t] = f = AccessTools.Field(t, "count");
            return ToFloat(f?.GetValue(c), 0f);
        }

        public static void OnLevelForgotten(ushort level) =>
            LevelKeys.Forget(_byId, level, (_, r) =>
            {
                if (!Net.Active) Release(r);
                foreach (var key in _brakes.Where(kv => kv.Value == r).Select(kv => kv.Key).ToList()) _brakes.Remove(key);
            });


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
            if (r.ZoneCol == null) return RideMath.IsPast(Vector3.Dot(p - r.From, r.Dir), r.Near, Margin);
            if (InZone(r.ZoneCol, p, Margin)) return true;
            return p.y >= ZoneBox(r.ZoneCol).min.y - PastBelow && RideMath.IsPast(Vector3.Dot(p - r.From, r.Dir), r.Near, Margin);
        }

        private static bool Arms(ZoneRide r, Vector3 p)
        {
            if (r.Rule == Rule.Past)
            {
                if (r.ZoneCol == null || !Meets(r, p)) return false;
                var box = ZoneBox(r.ZoneCol);
                var flat = p - box.center; flat.y = 0f;
                return p.y <= box.max.y + ArmAbove && flat.magnitude <= ArmReach;
            }
            return r.ZoneCol != null && InZone(r.ZoneCol, p, Margin * 0.5f);
        }

        private static string WaitText(ZoneRide r, List<string> missing) => r.Rule == Rule.Aboard
            ? RideMath.WaitText(r.Label, missing, "leave", "get in")
            : RideMath.WaitText(r.Label, missing, "fall", "get past it");


        internal static void Tick()
        {
            if (!Net.Active || _byId.Count == 0) return;
            float now = Time.time;
            foreach (var r in _byId.Values)
            {
                if (r.Departed || r.Zone == null) continue;
                if (!r.Braked && r.Counters.Count > 0 && now >= r.NextCounter)
                {
                    r.NextCounter = now + 0.2f;
                    foreach (var (c, at) in r.Counters)
                        if (c != null && CountOf(c) >= at)
                        {
                            r.Braked = true;
                            CtLog.Info($"[Rides] {r} started its fall by its own chain here (counter '{c.name}' reached {at:0}): zone stays held until everybody is past, it finishes the fall");
                            break;
                        }
                }
                if (!Net.IsHost || now < r.NextCheck) continue;
                r.NextCheck = now + 0.2f;
                bool armed = false;
                var riders = new List<RideMath.Rider>();
                var waiting = new List<NetPlayer>();
                foreach (var p in PlayerRegistry.InRun)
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
                        if (p.IsLocal) TipText.Show(text); else Net.Send(new HatchWaitMsg { Text = text }, Target.ToPeer(p.Peer));
                    }
                }
            }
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
                GameFields.TriggerZoneHasRun(r.Zone) = true;
                r.Zone.onEnter?.Invoke(Body() ?? r.Zone.transform);
            }
            catch (Exception e) { CtLog.Warn($"[Rides] {r} chain: {e.Message}"); }
        }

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
            foreach (var r in _byId.Values) sb.Append($"; {r.Label} {r.Name} departed={r.Departed} braked={r.Braked} armed={r.Armed} hasRun={(r.Zone != null && GameFields.TriggerZoneHasRun(r.Zone))}");
            return sb.ToString();
        }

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
                foreach (var p in PlayerRegistry.InRun)
                    if (p != null) sb.Append($"\n    player {p.Name}#{p.Peer}{(p.IsLocal ? "(local)" : "")}{(p.Alive ? "" : "(dead)")} pos {p.Position} {(r.Rule == Rule.Aboard ? "aboard" : "past")}={Meets(r, p.Position)} arms={Arms(r, p.Position)}");
            }
            return sb.ToString();
        }
    }
}
