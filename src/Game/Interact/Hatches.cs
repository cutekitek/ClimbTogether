using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Events;

namespace ClimbTogether.Game.Interact
{
    /// <summary>
    /// Hatches. Two vanilla mechanisms (found with the dev action <c>massscan</c>, see docs/analysis/07-death-mass-lifecycle.md):
    /// <list type="bullet">
    /// <item><b>Animator hatches</b> ("SiloDoor" between the Silos rooms, and other door-like animators): a player
    /// UT_TriggerZone "Close Trigger" calls <c>UT_SimpleAnimatorController.SetAnimatorBool("close:true")</c>; the close
    /// animation's events then arm "FailuretoAscendTrigger" (mass speed 3 + ACH_LOCKEDOUT for whoever is left below) and
    /// the crush zones. Doors.cs did not recognise that call, so every machine closed its own copy when its own player
    /// passed. Now: door-like animator bools (name contains "open"/"close") are host-authoritative world state
    /// (<see cref="WorldStateKind.Hatch"/>: live, level requests, join); clients never close one themselves; the close
    /// trigger is a Doors gated zone (fires once every living player has passed, then clients replay it).</item>
    /// <item><b>Seal buttons</b> (the large hatch of the second rest room, Campaign_Interlude_Silo_To_Pipeworks_01
    /// "Lockdown Sequence/Prop_Button_02_Switch"): a CL_Button whose chain stops the mass (UT_GooTrigger.Check →
    /// SetSpeedMult(0), load state "doorSealed" → Door_Airlock_Giant_01 "forceclose" + SetSpeedMult(0) ...). The press
    /// is a session progression event: the host accepts it only when every living player is above the hatch
    /// (<see cref="PassY"/>), otherwise the presser sees who is missing. Clients do not mirror it; the host runs it and
    /// relays it to everybody (presser included); joiners replay it from the world state.</item>
    /// </list>
    /// </summary>
    public static class Hatches
    {
        /// <summary>A living player must be at most this far below a seal button (and above the hatch it closes).</summary>
        public const float BelowButton = 3.5f;

        private sealed class Seal
        {
            public NetId Id;
            public CL_Button Button;
            public Transform Door;
            public bool Sealed;
            public string Name => Button != null ? Button.name : "?";
        }

        private static readonly Dictionary<int, Seal> _seals = new Dictionary<int, Seal>();
        private static readonly Dictionary<NetId, Seal> _sealsById = new Dictionary<NetId, Seal>();
        private static readonly Dictionary<NetId, int> _deferred = new Dictionary<NetId, int>();
        private static float _nextDeferred;

        public static int SealsPressed, SealsDenied, SealRequests, ClosesBlocked, BoolsRecorded, BoolsApplied;

        public static void Init() => Net.On<HatchWaitMsg>(OnWait);

        public static void Reset() { _seals.Clear(); _sealsById.Clear(); _deferred.Clear(); _sealReplay.Clear(); }

        // ======================= level lifecycle =======================

        public static void OnLevelIndexed(ushort level, Transform root)
        {
            if (!Net.Active || root == null) return;
            foreach (var b in root.GetComponentsInChildren<CL_Button>(true))
            {
                if (b == null || !StaticIds.TryGet(b.transform, out var id) || !id.IsStatic) continue;
                Transform door = null;
                bool stops = false;
                try { stops = StopsMass(b, ref door); }
                catch (Exception e) { CtLog.Debug("[Hatches] scan: " + e.Message); }
                if (!stops) continue;
                var s = new Seal { Id = id, Button = b, Door = door };
                _seals[b.GetInstanceID()] = s;
                _sealsById[id] = s;
                CtLog.Info($"[Hatches] level {level}: seal button '{b.name}' {id} at y {b.transform.position.y:0.0}" +
                           $" (hatch '{(door != null ? door.name : "-")}' y {(door != null ? door.position.y : float.NaN):0.0}; pass line y {PassY(s):0.0})");
            }
        }

        public static void OnLevelForgotten(ushort level)
        {
            ushort key = NetId.LevelInstanceKey(level);
            List<NetId> rm = null;
            foreach (var id in _sealsById.Keys) if (id.LevelInstance == key) (rm ?? (rm = new List<NetId>())).Add(id);
            if (rm != null)
                foreach (var id in rm)
                {
                    var s = _sealsById[id];
                    _sealsById.Remove(id);
                    if (s.Button != null) _seals.Remove(s.Button.GetInstanceID());
                }
            List<NetId> rd = null;
            foreach (var id in _deferred.Keys) if (id.LevelInstance == key) (rd ?? (rd = new List<NetId>())).Add(id);
            if (rd != null) foreach (var id in rd) _deferred.Remove(id);
        }

        // ======================= seal buttons =======================

        /// <summary>World y every living player must be above before the seal may be pressed.</summary>
        private static float PassY(Seal s)
        {
            if (s.Button == null) return float.NegativeInfinity;
            float by = s.Button.transform.position.y;
            float y = by - BelowButton;
            if (s.Door != null && s.Door.position.y < by) y = Mathf.Max(y, s.Door.position.y + 1.5f);
            return y;
        }

        /// <summary>Host: names of living players still below the hatch (empty = everybody is past it).</summary>
        private static List<string> Waiting(Seal s)
        {
            var list = new List<string>();
            float pass = PassY(s);
            foreach (var p in PlayerRegistry.All)
            {
                if (p == null || !p.Alive) continue;
                if (!p.IsLocal && p.TargetObject == null) { list.Add(p.Name); continue; }   // position unknown here
                if (p.Position.y < pass) list.Add(p.Name);
            }
            return list;
        }

        public static bool IsSeal(CL_Button b) => b != null && _seals.ContainsKey(b.GetInstanceID());

        /// <summary>CL_Button.Interact prefix (before Clickables). True = run vanilla.</summary>
        internal static bool BeforePress(CL_Button b)
        {
            if (!Net.Active || b == null || !_seals.TryGetValue(b.GetInstanceID(), out var s)) return true;
            if (Net.Suppressed) { s.Sealed = true; return true; }   // host-accepted press replayed here / join replay
            if (s.Sealed) return true;                               // already sealed: vanilla (button is disabled)
            if (Net.IsClient)
            {
                // never mirrored: closing the hatch / stopping the mass is the host's decision
                SealRequests++;
                Net.Send(new ButtonPress { Id = s.Id }, Target.Host);
                return false;
            }
            var waiting = Waiting(s);
            if (waiting.Count > 0)
            {
                SealsDenied++;
                string text = WaitText(waiting);
                CtLog.Info($"[Hatches] seal '{s.Name}' refused: {text}");
                Show(text);
                return false;
            }
            Accept(s, Net.LocalPeer);
            return true;   // Clickables broadcasts the press to everybody
        }

        /// <summary>Host, Clickables.OnPress for a client's press. False = refused (the client is told why).</summary>
        internal static bool HostMayPress(CL_Button b, byte sender)
        {
            if (b == null || !_seals.TryGetValue(b.GetInstanceID(), out var s) || s.Sealed) return true;
            var waiting = Waiting(s);
            if (waiting.Count > 0)
            {
                SealsDenied++;
                string text = WaitText(waiting);
                CtLog.Info($"[Hatches] seal '{s.Name}' pressed by #{sender} refused: {text}");
                Net.Send(new HatchWaitMsg { Text = text }, Target.ToPeer(sender));
                return false;
            }
            Accept(s, sender);
            return true;
        }

        private static void Accept(Seal s, byte presser)
        {
            s.Sealed = true;
            SealsPressed++;
            CtLog.Info($"[Hatches] every living player is past the hatch: seal '{s.Name}' {s.Id} pressed by #{presser} (session-wide)");
            WorldStates.Record(s.Button, WorldStateKind.Hatch, 1);
        }

        private static string WaitText(List<string> waiting) => "The hatch can't be sealed yet: waiting for " + string.Join(", ", waiting) + " to climb up";

        private static void Show(string text)
        {
            try { CL_UIManager.instance?.tipHeader?.ShowText(text); } catch { }
        }

        private static void OnWait(HatchWaitMsg m, MessageContext ctx)
        {
            if (!ctx.FromHost || string.IsNullOrEmpty(m.Text)) return;
            Show(m.Text);
        }

        // -------- chain analysis --------

        private static bool StopsMass(Component c, ref Transform door)
        {
            bool stops = false;
            for (var t = c.GetType(); t != null && t != typeof(MonoBehaviour); t = t.BaseType)
                foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly))
                    if (typeof(UnityEventBase).IsAssignableFrom(f.FieldType) && f.GetValue(c) is UnityEventBase ev)
                        stops |= Chain(ev, 0, c.transform.position.y, ref door);
            return stops;
        }

        private static bool Chain(UnityEventBase ev, int depth, float buttonY, ref Transform door)
        {
            if (ev == null || depth > 4) return false;
            bool stops = false;
            int n = ev.GetPersistentEventCount();
            for (int i = 0; i < n; i++)
            {
                var target = ev.GetPersistentTarget(i);
                string m = ev.GetPersistentMethodName(i) ?? "";
                if (target == null) continue;
                switch (target)
                {
                    case UT_GooController _:
                        if ((m == "SetSpeedMult" || m == "SetSpeed") && Mathf.Approximately(UnityEventArgs.Float(ev, i), 0f)) stops = true;
                        else if ((m == "SetActive" || m == "SetGooObjectActive") && !UnityEventArgs.Bool(ev, i)) stops = true;
                        else if (m == "DestroyMass") stops = true;
                        break;
                    case M_Level lvl:
                        if (m == "SetMassSpeedMult" && Mathf.Approximately(UnityEventArgs.Float(ev, i), 0f)) stops = true;
                        else if ((m == "SetLoadState" || m == "PlayLoadState") && lvl.loadStates != null)
                        {
                            string s = UnityEventArgs.String(ev, i);
                            foreach (var ls in lvl.loadStates) if (ls != null && ls.name == s) stops |= Chain(ls.stateEvent, depth + 1, buttonY, ref door);
                        }
                        break;
                    case UT_GooTrigger gt:
                        if (m == "Check") stops |= Chain(gt.outputEvent, depth + 1, buttonY, ref door);
                        break;
                    case UT_EventController ec:
                        if (ec.events == null) break;
                        string name = m == "PlayEvent" ? UnityEventArgs.String(ev, i) : null;
                        if (m != "PlayEvent" && m != "PlayAllEvents") break;
                        foreach (var e in ec.events) if (e != null && (name == null || e.name == name)) stops |= Chain(e.playEvents, depth + 1, buttonY, ref door);
                        break;
                    case Animator an:
                        if ((m == "SetTrigger" || m == "SetBool") && IsCloseWord(UnityEventArgs.String(ev, i))) Door(an.transform, buttonY, ref door);
                        break;
                    case UT_SimpleAnimatorController sac:
                        if (m == "SetAnimatorBool" && IsClosingArg(UnityEventArgs.String(ev, i))) Door(sac.transform, buttonY, ref door);
                        break;
                    case UT_Door d:
                        if (m == "Close" || m == "Deactivate") Door(d.transform, buttonY, ref door);
                        break;
                }
            }
            return stops;
        }

        private static void Door(Transform t, float buttonY, ref Transform door)
        {
            if (t == null || t.position.y >= buttonY) return;
            if (door == null || t.position.y > door.position.y) door = t;
        }

        private static bool IsCloseWord(string s) =>
            s != null && (s.IndexOf("close", StringComparison.OrdinalIgnoreCase) >= 0 || s.IndexOf("seal", StringComparison.OrdinalIgnoreCase) >= 0 ||
                          s.IndexOf("shut", StringComparison.OrdinalIgnoreCase) >= 0);

        // ======================= animator hatches =======================

        /// <summary>"name:bool" argument of UT_SimpleAnimatorController.SetAnimatorBool for a door-like bool.</summary>
        internal static bool TryParseDoorBool(string s, out string name, out bool value)
        {
            name = null; value = false;
            if (string.IsNullOrEmpty(s)) return false;
            var parts = s.Split(':');
            if (parts.Length != 2 || !bool.TryParse(parts[1], out value)) return false;
            name = parts[0];
            return name.IndexOf("open", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("close", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>Does this SetAnimatorBool argument close something ("close:true", "open:false")?</summary>
        internal static bool IsClosingArg(string s)
        {
            if (!TryParseDoorBool(s, out var name, out var value)) return false;
            return name.IndexOf("close", StringComparison.OrdinalIgnoreCase) >= 0 ? value : !value;
        }

        internal static int Encode(string name, bool value) => (Animator.StringToHash(name) & ~1) | (value ? 1 : 0);

        private static bool Synced(Component c, out NetId id) => StaticIds.TryGet(c.transform, out id) && id.IsStatic;

        /// <summary>UT_SimpleAnimatorController.SetAnimatorBool prefix. True = run vanilla.</summary>
        internal static bool BeforeSetBool(UT_SimpleAnimatorController c, string s)
        {
            if (Net.IsHost && IsClosingArg(s) && DoorSwitches.HoldClose(c, s)) return false;   // timer close vs. doorway (DoorSwitches)
            if (!Net.IsClient || Net.Suppressed || c == null) return true;
            if (!IsClosingArg(s) || !Synced(c, out _)) return true;
            // clients never close a synced hatch themselves (host values and host-fired zones do)
            ClosesBlocked++;
            return false;
        }

        /// <summary>Postfix (host): record the authoritative door-like bool.</summary>
        internal static void AfterSetBool(UT_SimpleAnimatorController c, string s)
        {
            if (!Net.IsHost || c == null || !TryParseDoorBool(s, out var name, out var value)) return;
            BoolsRecorded++;
            WorldStates.Record(c, WorldStateKind.Hatch, Encode(name, value));
        }

        /// <summary>Client: apply a host value of kind Hatch (inside WorldStates' apply scope).</summary>
        internal static bool Apply(Transform t, int value)
        {
            if (t == null || !StaticIds.TryGet(t, out var id)) return false;
            var sac = t.GetComponent<UT_SimpleAnimatorController>();
            if (sac != null) return ApplyBool(sac, id, value);
            var b = t.GetComponent<CL_Button>();
            if (b != null && _seals.TryGetValue(b.GetInstanceID(), out var s) && value == 1 && !s.Sealed)
            {
                // a joiner / late level: replay the seal chain once. Live, the host's relayed press usually comes with
                // it (and marks the seal), so give it a moment before replaying (no double toggle / load state).
                _sealReplay[id] = Time.time + SealReplayDelay;
                return false;
            }
            return false;
        }

        private const float SealReplayDelay = 2f;
        private static readonly Dictionary<NetId, float> _sealReplay = new Dictionary<NetId, float>();

        private static void TickSealReplays()
        {
            List<NetId> done = null;
            foreach (var kv in _sealReplay)
            {
                if (Time.time < kv.Value) continue;
                if (!_sealsById.TryGetValue(kv.Key, out var s) || s.Button == null || s.Sealed) { (done ?? (done = new List<NetId>())).Add(kv.Key); continue; }
                if (!s.Button.gameObject.activeInHierarchy) continue;   // coroutines need an active object; wait for the level
                (done ?? (done = new List<NetId>())).Add(kv.Key);
                using (InteractScope.Apply())
                {
                    try { Clickables.Cooldown(s.Button) = false; s.Button.Interact(Clickable.InteractionInfo.CreateNewInfo(ENT_Player.GetPlayer())); }
                    catch (Exception e) { CtLog.Warn("[Hatches] seal replay: " + e.Message); }
                }
                s.Sealed = true;
                CtLog.Info($"[Hatches] replayed seal '{s.Name}' {kv.Key} from the host state (join / late level)");
            }
            if (done != null) foreach (var id in done) _sealReplay.Remove(id);
        }

        private static bool ApplyBool(UT_SimpleAnimatorController sac, NetId id, int value)
        {
            var an = sac.GetComponent<Animator>();
            if (an == null) return false;
            if (!an.isActiveAndEnabled || an.runtimeAnimatorController == null) { _deferred[id] = value; return false; }
            _deferred.Remove(id);
            bool v = (value & 1) != 0;
            foreach (var p in an.parameters)
            {
                if (p.type != AnimatorControllerParameterType.Bool || (p.nameHash & ~1) != (value & ~1)) continue;
                if (an.GetBool(p.nameHash) == v) return false;
                sac.SetAnimatorBool(p.name + ":" + (v ? "true" : "false"));
                BoolsApplied++;
                return true;
            }
            return false;
        }

        /// <summary>Client: values that arrived while the hatch's animator was inactive (level streamed out).</summary>
        internal static void TickClient()
        {
            if (!Net.IsClient || (_deferred.Count == 0 && _sealReplay.Count == 0) || Time.time < _nextDeferred) return;
            _nextDeferred = Time.time + 0.5f;
            if (_sealReplay.Count > 0) TickSealReplays();
            var list = new List<KeyValuePair<NetId, int>>(_deferred);
            foreach (var kv in list)
            {
                if (!StaticIds.TryResolve(kv.Key, out var t) || t == null) continue;
                var sac = t.GetComponent<UT_SimpleAnimatorController>();
                if (sac == null) { _deferred.Remove(kv.Key); continue; }
                using (InteractScope.Apply()) ApplyBool(sac, kv.Key, kv.Value);
            }
        }

        public static string Describe() =>
            $"hatches seals={_seals.Count} pressed={SealsPressed} denied={SealsDenied} requests={SealRequests} bools rec/applied={BoolsRecorded}/{BoolsApplied} closesBlocked={ClosesBlocked} deferred={_deferred.Count}";

        // ======================= dev helpers (DevModule: tpseal, pressseal, tphatch) =======================

        public static string DevGoSeal(ENT_Player player, float back)
        {
            foreach (var s in _sealsById.Values)
            {
                if (s.Button == null || !s.Button.gameObject.activeInHierarchy) continue;
                var f = s.Button.transform.forward; f.y = 0f;
                var pos = s.Button.transform.position + (f.sqrMagnitude > 0.01f ? f.normalized : Vector3.forward) * back;
                pos.y = s.Button.transform.position.y - 0.5f;
                player.Teleport(pos);
                return $"teleported to seal '{s.Name}' {s.Id} at {pos} (button y {s.Button.transform.position.y:0.0}, pass line {PassY(s):0.0})";
            }
            return "no active seal button";
        }

        public static string DevPressSeal(ENT_Player player)
        {
            foreach (var s in _sealsById.Values)
            {
                if (s.Button == null || !s.Button.gameObject.activeInHierarchy) continue;
                s.Button.Interact(Clickable.InteractionInfo.CreateNewInfo(player));
                return $"pressed seal '{s.Name}' {s.Id} (sealed now {s.Sealed})";
            }
            return "no active seal button";
        }

        /// <summary>Teleport into (dy 0) or above (dy &gt; 0) the nearest player zone that closes an animator hatch.</summary>
        public static string DevGoHatchTrigger(ENT_Player player, float dy)
        {
            UT_TriggerZone best = null; float bd = float.MaxValue;
            foreach (var tz in UnityEngine.Object.FindObjectsByType<UT_TriggerZone>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (tz == null || tz.onEnter == null) continue;
                bool hatch = false;
                for (int i = 0; i < tz.onEnter.GetPersistentEventCount(); i++)
                    if (tz.onEnter.GetPersistentTarget(i) is UT_SimpleAnimatorController && IsClosingArg(UnityEventArgs.String(tz.onEnter, i))) hatch = true;
                if (!hatch) continue;
                float d = (tz.transform.position - player.transform.position).sqrMagnitude;
                if (d < bd) { bd = d; best = tz; }
            }
            if (best == null) return "no active hatch close trigger";
            var col = best.GetComponent<Collider>();
            var pos = (col != null ? col.bounds.center : best.transform.position) + Vector3.up * dy;
            player.Teleport(pos);
            StaticIds.TryGet(best.transform, out var id);
            return $"teleported {(dy > 0 ? dy + " m above" : "into")} hatch trigger '{best.name}' {id} of '{best.transform.parent?.name}' at {pos} (level {LevelSpace.LevelOf(best.transform)})";
        }

        /// <summary>Dev: state of the seal buttons and door-like animators near a position.</summary>
        public static string Dump(Vector3 pos, float r)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var s in _sealsById.Values)
            {
                if (s.Button == null) continue;
                var w = Net.IsHost ? Waiting(s) : new List<string>();
                sb.Append($"seal '{s.Name}' {s.Id} y {s.Button.transform.position.y:0.0} pass {PassY(s):0.0} sealed {s.Sealed} waiting [{string.Join(",", w)}]; ");
            }
            foreach (var sac in UnityEngine.Object.FindObjectsByType<UT_SimpleAnimatorController>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (sac == null || (sac.transform.position - pos).sqrMagnitude > r * r) continue;
                var an = sac.GetComponent<Animator>();
                if (an == null || !an.isActiveAndEnabled) continue;
                StaticIds.TryGet(sac.transform, out var id);
                sb.Append($"{sac.name}{id}@{sac.transform.position.y:0.0}:");
                foreach (var p in an.parameters) if (p.type == AnimatorControllerParameterType.Bool) sb.Append($"{p.name}={an.GetBool(p.nameHash)},");
                sb.Append("; ");
            }
            return sb.ToString();
        }
    }

    /// <summary>Persistent-call arguments of a UnityEvent (UnityEngine internals, read by reflection).</summary>
    internal static class UnityEventArgs
    {
        private static FieldInfo _fGroup, _fCalls, _fArgs, _aFloat, _aString, _aBool;

        private static object Args(UnityEventBase ev, int index)
        {
            try
            {
                if (_fGroup == null) _fGroup = AccessTools.Field(typeof(UnityEventBase), "m_PersistentCalls");
                var group = _fGroup?.GetValue(ev);
                if (group == null) return null;
                if (_fCalls == null) _fCalls = AccessTools.Field(group.GetType(), "m_Calls");
                if (!(_fCalls?.GetValue(group) is IList calls) || index >= calls.Count || calls[index] == null) return null;
                var call = calls[index];
                if (_fArgs == null) _fArgs = AccessTools.Field(call.GetType(), "m_Arguments");
                var args = _fArgs?.GetValue(call);
                if (args != null && _aFloat == null)
                {
                    _aFloat = AccessTools.Field(args.GetType(), "m_FloatArgument");
                    _aString = AccessTools.Field(args.GetType(), "m_StringArgument");
                    _aBool = AccessTools.Field(args.GetType(), "m_BoolArgument");
                }
                return args;
            }
            catch { return null; }
        }

        public static float Float(UnityEventBase ev, int i) { var a = Args(ev, i); try { return a != null && _aFloat != null ? Convert.ToSingle(_aFloat.GetValue(a)) : float.NaN; } catch { return float.NaN; } }
        public static bool Bool(UnityEventBase ev, int i) { var a = Args(ev, i); try { return a != null && _aBool != null && (bool)_aBool.GetValue(a); } catch { return false; } }
        public static string String(UnityEventBase ev, int i) { var a = Args(ev, i); try { return a != null && _aString != null ? _aString.GetValue(a) as string : null; } catch { return null; } }
    }

    /// <summary>Host → client: your press of a seal button was refused; show why.</summary>
    [NetMessage(MsgIds.InteractBase + 12, HostOnly = true)]
    public struct HatchWaitMsg : INetMessage
    {
        public string Text;
        public void Write(BitWriter w) => w.WriteString(Text, 200);
        public void Read(BitReader r) => Text = r.ReadString(200);
    }

    [HarmonyPatch(typeof(UT_SimpleAnimatorController), nameof(UT_SimpleAnimatorController.SetAnimatorBool))]
    internal static class Patch_UT_SimpleAnimatorController_SetAnimatorBool
    {
        private static bool Prefix(UT_SimpleAnimatorController __instance, string s) => Hatches.BeforeSetBool(__instance, s);
        private static void Postfix(UT_SimpleAnimatorController __instance, string s) { if (Net.IsHost) Hatches.AfterSetBool(__instance, s); }
    }
}
