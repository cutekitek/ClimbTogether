using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace ClimbTogether
{
    public static class Diagnostics
    {
        public const string ConventionSuffix = "Debug";

        private static readonly List<(string Name, Func<string> Describe)> _registered = new List<(string, Func<string>)>();
        private static (string Name, Func<string> Describe)[] _discovered;

        public static void Register(string name, Func<string> describe)
        {
            if (string.IsNullOrEmpty(name) || describe == null) return;
            _registered.RemoveAll(s => s.Name == name);
            _registered.Add((name, describe));
        }

        public static IReadOnlyList<(string Name, Func<string> Describe)> Registered => _registered;

        public static IReadOnlyList<(string Name, Func<string> Describe)> Discovered
        {
            get
            {
                if (_discovered == null) _discovered = Discover();
                return _discovered;
            }
        }

        public static IEnumerable<(string Name, Func<string> Describe)> All()
        {
            foreach (var s in _registered) yield return s;
            foreach (var s in Discovered)
                if (!_registered.Any(r => r.Name == s.Name)) yield return s;
        }

        private static (string, Func<string>)[] Discover()
        {
            try
            {
                Type[] types;
                try { types = typeof(Diagnostics).Assembly.GetTypes(); }
                catch (ReflectionTypeLoadException e) { types = e.Types.Where(t => t != null).ToArray(); }
                return types
                    .Where(t => t.Name.EndsWith(ConventionSuffix) && t.Namespace != null && t.Namespace.StartsWith("ClimbTogether"))
                    .Select(t => (t, m: t.GetMethod("Describe", BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null)))
                    .Where(x => x.m != null && x.m.ReturnType == typeof(string))
                    .Select(x => (x.t.Name, (Func<string>)Delegate.CreateDelegate(typeof(Func<string>), x.m)))
                    .ToArray();
            }
            catch (Exception e)
            {
                CtLog.Warn("Diagnostics: discovery failed: " + e.Message);
                return Array.Empty<(string, Func<string>)>();
            }
        }
    }
}
