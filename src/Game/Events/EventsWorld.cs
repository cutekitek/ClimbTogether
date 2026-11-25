using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Events
{
    /// <summary>
    /// World state owned by event logic: locator SetActive (events), Event_Cold blizzards, Event_HerDomain countdown,
    /// announcements emitted by host-only event code, and the Cheatrooms_Jack chaser spawn.
    /// </summary>
    internal static class EventsWorld
    {
        /// <summary>&gt;0 while host-only event code runs whose announcements must be mirrored to clients.</summary>
        internal static int CaptureAnnouncements;

        // client pending applications for objects whose level is not loaded here yet
        private static readonly Dictionary<NetId, bool> _pendingLocators = new Dictionary<NetId, bool>();
        private static readonly Dictionary<NetId, (float remaining, double hostTime)> _pendingHerDomain = new Dictionary<NetId, (float, double)>();
        private static (bool has, float remaining, double hostTime)? _pendingCold;

        internal static void ResetRunState()
        {
            CaptureAnnouncements = 0;
            _pendingLocators.Clear();
            _pendingHerDomain.Clear();
            _pendingCold = null;
        }

        internal static int PendingCount => _pendingLocators.Count + _pendingHerDomain.Count + (_pendingCold.HasValue ? 1 : 0);

        // ============================================================ locators
        internal static void BroadcastLocatorState(string groupId, bool state)
        {
            var group = UT_Locator.GetLocatorGroup(groupId);
            var all = group?.GetAllLocators();
            if (all == null) return;
            var ids = new List<NetId>(all.Count);
            bool fallback = false;
            foreach (var loc in all)
            {
                if (loc == null) continue;
                if (StaticIds.TryGet(loc.transform, out var id)) { ids.Add(id); EventsHost.LocatorLedger[id] = state; }
                else fallback = true;
            }
            if (fallback) EventsHost.LocatorGroupLedger[groupId] = state;
            if (ids.Count == 0)
            {
                if (fallback) Net.Send(new EvLocatorActiveMsg { Group = groupId, State = state, GroupFallback = true, Ids = Array.Empty<NetId>() }, Target.Others);
                return;
            }
            for (int start = 0; start < ids.Count; start += EvLimits.MaxLocatorIds)
            {
                int n = Math.Min(EvLimits.MaxLocatorIds, ids.Count - start);
                Net.Send(new EvLocatorActiveMsg { Group = groupId, State = state, GroupFallback = fallback && start == 0, Ids = ids.GetRange(start, n).ToArray() }, Target.Others);
            }
        }

        internal static void OnLocatorActive(EvLocatorActiveMsg m, MessageContext ctx)
        {
            if (!Net.IsClient || !ctx.FromHost) return;
            if (m.Ids != null) foreach (var id in m.Ids) ApplyLocator(id, m.State);
            if (m.GroupFallback) ApplyGroupFallback(m.Group, m.State);
        }

        internal static void ApplyLocator(NetId id, bool state)
        {
            if (StaticIds.TryResolve(id, out var t)) { _pendingLocators.Remove(id); t.gameObject.SetActive(state); }
            else _pendingLocators[id] = state;
        }

        /// <summary>Unindexed locators of the group (runtime objects): apply by group id.</summary>
        internal static void ApplyGroupFallback(string groupId, bool state)
        {
            var all = UT_Locator.GetLocatorGroup(groupId)?.GetAllLocators();
            if (all == null) return;
            foreach (var loc in all.ToArray())
                if (loc != null && !StaticIds.TryGet(loc.transform, out _)) loc.gameObject.SetActive(state);
        }

        // ============================================================ Event_Cold
        private static readonly FieldInfo F_coldInstance = EventsRuntime.Field(typeof(Event_Cold), "instance");
        internal static readonly AccessTools.FieldRef<Event_Cold, bool> F_hasBlizzard = EventsRuntime.Ref<Event_Cold, bool>("hasBlizzard");
        internal static readonly AccessTools.FieldRef<Event_Cold, float> F_blizzardRemaining = EventsRuntime.Ref<Event_Cold, float>("blizzardTimeRemaining");
        internal static readonly AccessTools.FieldRef<Event_Cold, float> F_nextBlizzard = EventsRuntime.Ref<Event_Cold, float>("nextBlizzardTime");
        internal static bool ColdApplying;

        internal static Event_Cold ColdInstance => F_coldInstance?.GetValue(null) as Event_Cold;

        internal static void OnColdState(EvColdStateMsg m, MessageContext ctx)
        {
            if (!Net.IsClient || !ctx.FromHost) return;
            _pendingCold = (m.HasBlizzard, m.Remaining, ctx.SentTime);
            TryApplyCold();
        }

        internal static void SetPendingCold(bool has, float remaining, double hostTime) { _pendingCold = (has, remaining, hostTime); TryApplyCold(); }

        private static void TryApplyCold()
        {
            if (_pendingCold == null) return;
            var cold = ColdInstance;
            if (cold == null || F_hasBlizzard == null || F_blizzardRemaining == null) return;
            var (has, remaining, hostTime) = _pendingCold.Value;
            _pendingCold = null;
            float left = remaining - (float)Math.Max(0, Net.Time - hostTime);
            F_hasBlizzard(cold) = has && left > 0f;
            F_blizzardRemaining(cold) = Math.Max(0f, left);
        }

        internal static void OnColdForceRequest(EvColdForceRequestMsg m, MessageContext ctx)
        {
            if (!Net.IsHost || ctx.Sender == NetConst.HostPeer) return;
            Event_Cold.ForceBlizzard(); // postfix broadcasts the result
        }

        internal static void BroadcastCold(Event_Cold cold)
        {
            if (cold == null || F_hasBlizzard == null || F_blizzardRemaining == null) return;
            Net.Send(new EvColdStateMsg { HasBlizzard = F_hasBlizzard(cold), Remaining = F_blizzardRemaining(cold) }, Target.Others);
        }

        // ============================================================ Event_HerDomain
        internal static readonly AccessTools.FieldRef<Event_HerDomain, float> F_herTimer = EventsRuntime.Ref<Event_HerDomain, float>("timer");
        internal static readonly AccessTools.FieldRef<Event_HerDomain, bool> F_herRunning = EventsRuntime.Ref<Event_HerDomain, bool>("timerIsRunning");

        internal static void BroadcastHerDomain(Event_HerDomain her)
        {
            if (her == null || F_herTimer == null) return;
            if (!StaticIds.TryGet(her.transform, out var id)) { CtLog.Debug("Events: Event_HerDomain has no static id; countdown not replicated"); return; }
            Net.Send(new EvHerDomainMsg { Id = id, Remaining = F_herTimer(her) }, Target.Others);
        }

        internal static void OnHerDomain(EvHerDomainMsg m, MessageContext ctx)
        {
            if (!Net.IsClient || !ctx.FromHost) return;
            ApplyHerDomain(m.Id, m.Remaining, ctx.SentTime);
        }

        internal static void ApplyHerDomain(NetId id, float remaining, double hostTime)
        {
            if (StaticIds.TryResolve(id, out var t) && t.TryGetComponent<Event_HerDomain>(out var her) && F_herTimer != null && F_herRunning != null)
            {
                _pendingHerDomain.Remove(id);
                F_herRunning(her) = true;
                F_herTimer(her) = remaining - (float)Math.Max(0, Net.Time - hostTime);
            }
            else _pendingHerDomain[id] = (remaining, hostTime);
        }

        // ============================================================ pending (levels streamed in later)
        internal static void RetryPending()
        {
            if (_pendingLocators.Count > 0)
                foreach (var kv in new List<KeyValuePair<NetId, bool>>(_pendingLocators)) ApplyLocator(kv.Key, kv.Value);
            if (_pendingHerDomain.Count > 0)
                foreach (var kv in new List<KeyValuePair<NetId, (float, double)>>(_pendingHerDomain)) ApplyHerDomain(kv.Key, kv.Value.Item1, kv.Value.Item2);
            TryApplyCold();
        }

        // ============================================================ announcements
        internal static void BroadcastAnnouncement(AudioClip clip, AudioClip tone, bool force)
        {
            if (clip == null) return;
            Net.Send(new EvAnnouncementMsg { Clip = clip.name, Tone = tone != null ? tone.name : "", Force = force }, Target.Others);
        }

        internal static void OnAnnouncement(EvAnnouncementMsg m, MessageContext ctx)
        {
            if (!Net.IsClient || !ctx.FromHost) return;
            var ac = AnnouncementController.instance;
            if (ac == null) return;
            var clip = EventsRuntime.FindClip(m.Clip);
            if (clip == null) { CtLog.Debug("Events: announcement clip not found: " + m.Clip); return; }
            var tone = string.IsNullOrEmpty(m.Tone) ? null : EventsRuntime.FindClip(m.Tone);
            ac.StartAnnouncement(clip, tone, m.Force);
        }

        // ============================================================ Cheatrooms_Jack chaser
        /// <summary>Replaces Object.Instantiate in Jack's WaitAndKillPlayer coroutine (host only runs it): spawn + announce.</summary>
        public static GameObject JackSpawn(GameObject prefab, Vector3 pos, Quaternion rot)
        {
            var go = UnityEngine.Object.Instantiate(prefab, pos, rot);
            if (Net.IsHost) SpawnRouting.Announce(go);
            return go;
        }
    }

    // ============================================================ patches
    [HarmonyPatch(typeof(Event_Cold), "LateUpdate")]
    internal static class Event_Cold_LateUpdate_Patch
    {
        /// <summary>Clients never schedule blizzards (their game time and rng draw count differ); the host's arrive as messages.</summary>
        private static void Prefix(Event_Cold __instance)
        {
            if (Net.IsClient && EventsWorld.F_nextBlizzard != null) EventsWorld.F_nextBlizzard(__instance) = float.MaxValue;
        }
    }

    [HarmonyPatch(typeof(Event_Cold), nameof(Event_Cold.StartBlizzard))]
    internal static class Event_Cold_StartBlizzard_Patch
    {
        private static bool Prefix()
        {
            if (!Net.IsClient || EventsWorld.ColdApplying) return true;
            Net.Send(new EvColdForceRequestMsg(), Target.Host); // client-side Event_Cold_Controller.StartBlizzard
            return false;
        }

        private static void Postfix(Event_Cold __instance)
        {
            if (Net.IsHost) EventsWorld.BroadcastCold(__instance);
        }
    }

    [HarmonyPatch(typeof(Event_HerDomain), nameof(Event_HerDomain.RunTimer))]
    internal static class Event_HerDomain_RunTimer_Patch
    {
        private static void Postfix(Event_HerDomain __instance)
        {
            if (Net.IsHost) EventsWorld.BroadcastHerDomain(__instance);
        }
    }

    [HarmonyPatch(typeof(AnnouncementController), nameof(AnnouncementController.StartAnnouncement))]
    internal static class AnnouncementController_StartAnnouncement_Patch
    {
        // Ambient announcements (AnnouncementController.Update timer, UnityEngine.Random) stay per peer: cosmetic, and
        // they play at the announcer closest to each player. Event announcements play once per peer because the
        // presentation modules run on every peer and host-only ones are mirrored (never both).
        private static bool Prefix() => !EventsRuntime.Silent;

        private static void Postfix(AudioClip announcementClip, AudioClip toneClip, bool force)
        {
            if (Net.IsHost && EventsWorld.CaptureAnnouncements > 0) EventsWorld.BroadcastAnnouncement(announcementClip, toneClip, force);
        }
    }

    [HarmonyPatch]
    internal static class Jack_WaitAndKillPlayer_Patch
    {
        // Compiler-generated iterator of the local function Update()::WaitAndKillPlayer – resolved dynamically.
        private static MethodBase TargetMethod()
        {
            var inner = AccessTools.FirstInner(typeof(SessionEventModule_Cheatrooms_Jack), t => t.Name.Contains("WaitAndKillPlayer"));
            return inner == null ? null : AccessTools.Method(inner, "MoveNext");
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var helper = AccessTools.Method(typeof(EventsWorld), nameof(EventsWorld.JackSpawn));
            bool done = false;
            foreach (var ci in instructions)
            {
                if (!done && (ci.opcode == OpCodes.Call || ci.opcode == OpCodes.Callvirt) && ci.operand is MethodInfo mi
                    && mi.Name == "Instantiate" && mi.DeclaringType == typeof(UnityEngine.Object) && mi.ReturnType == typeof(GameObject))
                {
                    var ps = mi.GetParameters();
                    if (ps.Length == 3 && ps[1].ParameterType == typeof(Vector3) && ps[2].ParameterType == typeof(Quaternion))
                    {
                        ci.opcode = OpCodes.Call;
                        ci.operand = helper;
                        done = true;
                    }
                }
                yield return ci;
            }
            if (!done) CtLog.Warn("Events: Jack chaser Instantiate not found – the chaser will not be replicated");
        }
    }
}
