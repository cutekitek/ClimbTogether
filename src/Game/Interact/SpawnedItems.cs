using System.Collections.Generic;
using System.Reflection;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ClimbTogether.Game.Interact
{
    internal static class SpawnedItems
    {
        internal static bool HasItem(GameObject go) => go != null && go.GetComponentInChildren<Item_Object>(true) != null;

        internal static T InstantiateInLevel<T>(T original, Vector3 position, Quaternion rotation) where T : Object
        {
            var made = Object.Instantiate(original, position, rotation);
            if (Net.Active && made is GameObject go && HasItem(go))
            {
                var parent = InteractScope.LevelParent(InteractScope.LevelFor(go.transform));
                if (parent != null) go.transform.SetParent(parent, true);
            }
            return made;
        }

        private static readonly MethodInfo InLevel = AccessTools.Method(typeof(SpawnedItems), nameof(InstantiateInLevel));

        internal static IEnumerable<CodeInstruction> Transpile(IEnumerable<CodeInstruction> instructions, string where)
            => InstantiateCalls.Redirect(instructions, InstantiateCalls.Shape.PosRot, InLevel,
                $"[Items] {where}: no Instantiate found; items spawned there are not synchronised");
    }

    [HarmonyPatch(typeof(HitEffectModule_SpawnObject), nameof(HitEffectModule_SpawnObject.OnHit))]
    internal static class Patch_HitEffectModule_SpawnObject_OnHit
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            => SpawnedItems.Transpile(instructions, "HitEffectModule_SpawnObject.OnHit");
    }
}
