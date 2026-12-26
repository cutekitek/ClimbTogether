using System;
using System.Collections;
using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.World
{
    internal static class HiddenWorld
    {
        public static bool Stepping { get; private set; }

        private static readonly List<GameObject> _paused = new List<GameObject>();

        public static bool CanStep(WorldLoader wl)
        {
            if (wl == null) return false;
            var parent = wl.transform.parent;
            return parent == null || parent.gameObject.activeInHierarchy;
        }

        public static void Step(WorldLoader wl, Action body)
        {
            if (Stepping || wl == null || wl.gameObject.activeSelf || !CanStep(wl)) { body(); return; }
            var root = wl.gameObject;
            _paused.Clear();
            foreach (Transform child in wl.transform)
                if (child.gameObject.activeSelf) _paused.Add(child.gameObject);
            foreach (var go in _paused) go.SetActive(false);
            Stepping = true;
            try
            {
                root.SetActive(true);
                body();
            }
            finally
            {
                if (root != null) root.SetActive(false);
                Stepping = false;
                foreach (var go in _paused) if (go != null) go.SetActive(true);
                _paused.Clear();
            }
        }

        public static void Generate(WorldLoader wl, IEnumerator generation)
        {
            if (generation == null) return;
            if (!Stepping && wl.gameObject.activeInHierarchy) wl.StartCoroutine(generation);
            else Plugin.StartRoutine(Pump(wl, generation));
        }

        private static IEnumerator Pump(WorldLoader wl, IEnumerator generation)
        {
            while (wl != null)
            {
                bool more = false;
                try { Step(wl, () => more = generation.MoveNext()); }
                catch (Exception e) { CtLog.Error("[World] generation while the world is hidden", e); yield break; }
                if (!more) yield break;
                yield return generation.Current;
            }
        }
    }

    [HarmonyPatch(typeof(CL_GameManager), nameof(CL_GameManager.SetLoading))]
    internal static class Patch_CL_GameManager_SetLoading_HiddenWorld
    {
        private static bool Prefix(bool b) => !HiddenWorld.Stepping || (!b && CL_GameManager.IsLoading());
    }

    [HarmonyPatch(typeof(WorldLoader), nameof(WorldLoader.GetClosestLevelToPosition))]
    internal static class Patch_WorldLoader_GetClosestLevelToPosition_HiddenWorld
    {
        private static bool Prefix(ref WorldLoader.LevelInfo __result)
        {
            if (!HiddenWorld.Stepping) return true;
            __result = null;
            return false;
        }
    }
}
