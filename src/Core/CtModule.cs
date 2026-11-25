using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using ClimbTogether.Net;

namespace ClimbTogether
{
    /// <summary>
    /// A feature module (World, Players, Entities...). Discovered by reflection: any non-abstract subclass in this
    /// assembly is instantiated once at startup, ordered by <see cref="Order"/>. Modules never reference each other's
    /// internals; they communicate through Net messages, the PlayerRegistry/LevelSpace/Replicator contracts and
    /// the small static "service" hooks documented in each contract.
    ///
    /// Harmony patches are separate [HarmonyPatch] classes (applied by PatchVerifier). RULE: every patch must fall
    /// through to vanilla behaviour when <c>!Net.Active</c>, so single player is unaffected.
    /// </summary>
    public abstract class CtModule
    {
        public abstract string Name { get; }
        /// <summary>Lower runs first. Session -100, Replication -90, World 0, Players 10, Entities 20, Interact 30, Economy 40, Events 50, UI 100.</summary>
        public virtual int Order => 0;

        /// <summary>Register message handlers, spawn kinds, JoinSync providers. Called once after patches are applied.</summary>
        public virtual void Init() { }
        public virtual void Update() { }
        public virtual void FixedUpdate() { }
        public virtual void LateUpdate() { }
        public virtual void OnGUI() { }
        /// <summary>Unity scene loaded ("Main-Menu", "Game-Main", ...).</summary>
        public virtual void OnSceneLoaded(string sceneName) { }
        public virtual void OnSessionStarted() { }
        public virtual void OnSessionEnded(string reason) { }
        public virtual void OnPeerJoined(NetPeerInfo peer) { }
        public virtual void OnPeerLeft(NetPeerInfo peer) { }
    }

    /// <summary>Owns module instances and fans out Unity callbacks with per-module exception isolation.</summary>
    public static class ModuleHost
    {
        private static readonly List<CtModule> _modules = new List<CtModule>();
        public static IReadOnlyList<CtModule> Modules => _modules;

        public static T Get<T>() where T : CtModule => _modules.OfType<T>().FirstOrDefault();

        internal static void Discover(Assembly asm)
        {
            Type[] types;
            try { types = asm.GetTypes(); } catch (ReflectionTypeLoadException e) { types = e.Types.Where(t => t != null).ToArray(); }
            foreach (var t in types)
            {
                if (t.IsAbstract || !typeof(CtModule).IsAssignableFrom(t)) continue;
                try { _modules.Add((CtModule)Activator.CreateInstance(t)); }
                catch (Exception e) { CtLog.Error("Creating module " + t.Name, e); }
            }
            _modules.Sort((a, b) => a.Order.CompareTo(b.Order));
            CtLog.Info("Modules: " + string.Join(", ", _modules.Select(m => m.Name)));

            Net.Net.SessionStarted += () => Each(m => m.OnSessionStarted(), "OnSessionStarted");
            Net.Net.SessionEnded += r => Each(m => m.OnSessionEnded(r), "OnSessionEnded");
            Net.Net.PeerJoined += p => Each(m => m.OnPeerJoined(p), "OnPeerJoined");
            Net.Net.PeerLeft += p => Each(m => m.OnPeerLeft(p), "OnPeerLeft");
        }

        internal static void InitAll() => Each(m => m.Init(), "Init");
        internal static void Update() => Each(m => m.Update(), "Update");
        internal static void FixedUpdate() => Each(m => m.FixedUpdate(), "FixedUpdate");
        internal static void LateUpdate() => Each(m => m.LateUpdate(), "LateUpdate");
        internal static void OnGUI() => Each(m => m.OnGUI(), "OnGUI");
        internal static void SceneLoaded(string name) => Each(m => m.OnSceneLoaded(name), "OnSceneLoaded");

        // Throttle repeated errors from the same module/callback so a broken Update doesn't flood the log.
        private static readonly Dictionary<string, int> _errorCounts = new Dictionary<string, int>();

        private static void Each(Action<CtModule> a, string what)
        {
            for (int i = 0; i < _modules.Count; i++)
            {
                var m = _modules[i];
                try { a(m); }
                catch (Exception e)
                {
                    string key = m.Name + "." + what;
                    _errorCounts.TryGetValue(key, out int n);
                    _errorCounts[key] = n + 1;
                    if (n < 5 || n % 600 == 0) CtLog.Error($"[{m.Name}] {what} failed (x{n + 1})", e);
                }
            }
        }
    }
}
