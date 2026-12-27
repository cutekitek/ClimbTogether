using System.Collections.Generic;
using ClimbTogether.Game.Interact;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Players.Chained
{
    internal static class DoorPinch
    {
        private const float ShutAt = 0.01f;
        private const float GiveUpSeconds = 60f;
        private const float AnimatorMinSeconds = 0.2f;
        private const float AnimatorMaxSeconds = 6f;
        private const int SettleSteps = 2;

        private sealed class Closing
        {
            public Component Door;
            public UT_Door Sliding;
            public Animator Animated;
            public float Since;
            public int Shut;
        }

        internal static readonly AccessTools.FieldRef<UT_Door, float> OpenAmount = AccessTools.FieldRefAccess<UT_Door, float>("lerpAmount");
        private static readonly List<Closing> _closing = new List<Closing>();

        public static int Watched, Tested, Pinches;

        public static void Reset() => _closing.Clear();

        public static bool IsShut(UT_Door d) => d != null && OpenAmount(d) <= ShutAt;

        public static void Watch(Component door)
        {
            if (door == null || !Net.IsHost || !Chain.Enabled) return;
            _closing.RemoveAll(c => c.Door == door);
            if (!DoorwayGeometry.DoorSized(door, out _)) return;
            Watched++;
            _closing.Add(new Closing { Door = door, Sliding = door as UT_Door, Animated = door is UT_Door ? null : door.GetComponent<Animator>(), Since = Time.time });
        }

        public static void Tick(IReadOnlyList<ChainLink> links, List<ChainLink> pinched)
        {
            for (int i = _closing.Count - 1; i >= 0; i--)
            {
                var c = _closing[i];
                if (c.Door == null || !c.Door.gameObject.activeInHierarchy || Time.time - c.Since > GiveUpSeconds) { _closing.RemoveAt(i); continue; }
                if (!Closed(c))
                {
                    c.Shut = 0;
                    if (c.Sliding != null && c.Sliding.IsOpen()) _closing.RemoveAt(i);
                    continue;
                }
                if (++c.Shut < SettleSteps) continue;
                _closing.RemoveAt(i);
                Tested++;
                foreach (var l in links)
                {
                    if (!l.Active || pinched.Contains(l) || !Crosses(l.Path, c.Door, out var at)) continue;
                    Pinches++;
                    l.PinchedAt = at;
                    pinched.Add(l);
                    CtLog.Info($"[Chained] '{c.Door.name}' shut on rope {l.A}-{l.B} at {at}");
                }
            }
        }

        private static bool Closed(Closing c)
        {
            if (c.Sliding != null) return IsShut(c.Sliding);
            float age = Time.time - c.Since;
            if (age < AnimatorMinSeconds) return false;
            if (c.Animated == null || age > AnimatorMaxSeconds) return true;
            return !c.Animated.IsInTransition(0) && c.Animated.GetCurrentAnimatorStateInfo(0).normalizedTime >= 1f;
        }

        private static bool Crosses(RopePath path, Component door, out Vector3 at)
        {
            at = default;
            var panels = door.GetComponentsInChildren<Collider>();
            Vector3 from = path.End(true);
            for (int i = 0; i <= path.Corners.Count; i++)
            {
                Vector3 to = i < path.Corners.Count ? path.Corners[i] : path.End(false);
                foreach (var c in panels)
                {
                    if (!c.enabled || c.isTrigger || c.GetComponentInParent<GameEntity>() != null) continue;
                    if (!Through(c, from, to, out at) && !Through(c, to, from, out at)) continue;
                    if (RopeSolids.ClearBesides(from, to, door.transform)) return true;
                    break;
                }
                from = to;
            }
            return false;
        }

        private static bool Through(Collider c, Vector3 from, Vector3 to, out Vector3 at)
        {
            Vector3 d = to - from;
            float len = d.magnitude;
            at = from;
            if (len < 1e-3f || !c.Raycast(new Ray(from, d / len), out var hit, len)) return false;
            at = hit.point;
            return true;
        }
    }

    [HarmonyPatch(typeof(UT_Door), nameof(UT_Door.Close))]
    internal static class Patch_UT_Door_Close_Chained
    {
        private static void Prefix(UT_Door __instance, out bool __state) => __state = __instance != null && __instance.IsOpen();

        private static void Postfix(UT_Door __instance, bool __state)
        {
            if (__state && !__instance.IsOpen()) DoorPinch.Watch(__instance);
        }
    }

    [HarmonyPatch(typeof(UT_Door), nameof(UT_Door.AddOpenAmount))]
    internal static class Patch_UT_Door_AddOpenAmount_Chained
    {
        private static void Prefix(UT_Door __instance, out bool __state) => __state = DoorPinch.IsShut(__instance);

        private static void Postfix(UT_Door __instance, bool __state)
        {
            if (!__state && DoorPinch.IsShut(__instance)) DoorPinch.Watch(__instance);
        }
    }

    [HarmonyPatch(typeof(UT_Door), nameof(UT_Door.SetOpenAmount))]
    internal static class Patch_UT_Door_SetOpenAmount_Chained
    {
        private static void Prefix(UT_Door __instance, out bool __state) => __state = DoorPinch.IsShut(__instance);

        private static void Postfix(UT_Door __instance, bool __state)
        {
            if (!__state && DoorPinch.IsShut(__instance)) DoorPinch.Watch(__instance);
        }
    }

    [HarmonyPatch(typeof(UT_SimpleAnimatorController), nameof(UT_SimpleAnimatorController.SetAnimatorBool))]
    internal static class Patch_UT_SimpleAnimatorController_SetAnimatorBool_Chained
    {
        private static void Postfix(UT_SimpleAnimatorController __instance, string s, bool __runOriginal)
        {
            if (__runOriginal && Hatches.IsClosingArg(s)) DoorPinch.Watch(__instance);
        }
    }
}
