using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;

namespace ClimbTogether
{
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class CriticalPatchAttribute : Attribute { }

    public static class PatchVerifier
    {
        public static readonly List<string> Failed = new List<string>();
        public static readonly List<string> FailedCritical = new List<string>();
        public static int Applied { get; private set; }

        public static bool MultiplayerSafe => FailedCritical.Count == 0;

        public static void PatchAll(Harmony harmony, Assembly asm)
        {
            Type[] types;
            try { types = asm.GetTypes(); } catch (ReflectionTypeLoadException e) { types = e.Types.Where(t => t != null).ToArray(); }

            foreach (var t in types)
            {
                if (!t.IsClass || t.GetCustomAttributes(typeof(HarmonyPatch), false).Length == 0 &&
                    !t.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic).Any(m => m.GetCustomAttributes(typeof(HarmonyPatch), false).Length > 0))
                    continue;
                bool critical = t.GetCustomAttribute<CriticalPatchAttribute>() != null;
                try
                {
                    var patched = harmony.CreateClassProcessor(t).Patch();
                    if (patched == null || patched.Count == 0)
                    {
                        Record(t, critical, "no target methods resolved");
                        continue;
                    }
                    Applied += patched.Count;
                }
                catch (Exception e)
                {
                    Record(t, critical, (e.InnerException ?? e).Message);
                }
            }

            CtLog.Info($"Harmony: {Applied} methods patched, {Failed.Count} patch classes failed ({FailedCritical.Count} critical).");
            foreach (var f in Failed) CtLog.Warn("  patch failed: " + f);
            if (!MultiplayerSafe) CtLog.Error("Critical patches failed — multiplayer is DISABLED for this game version.");
        }

        private static void Record(Type t, bool critical, string why)
        {
            string s = $"{t.FullName}{(critical ? " [critical]" : "")}: {why}";
            Failed.Add(s);
            if (critical) FailedCritical.Add(s);
        }
    }
}
