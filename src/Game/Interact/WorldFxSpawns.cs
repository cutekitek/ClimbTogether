using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ClimbTogether.Game.Interact
{
    /// <summary>
    /// Presentation objects spawned by HOST-ONLY spawners, replayed on every client.
    /// <para>Root cause (play test "Deadman's Handle": clients saw the lightning but no explosion / flash): the Abyss
    /// "Nuke Trigger" chain (M4_Abyss_Handle_01..03, Hand_01) starts <c>SessionEvent_Abyss_Nuke</c>, whose first module is
    /// a <c>SessionEventModule_LocatorSpawner</c> instantiating <c>Event_Nuke_FX</c> (the blast: flash, light, particles,
    /// shake, sound) at the "abyss-hab-distant" locator. Locator spawners run on the host only in a session (the spawn is
    /// placed around the trigger player with the event rng) and every spawn is handed to <c>SpawnRouting.Announce</c>.
    /// Only denizens, items and props have a SpawnRouting handler, so a pure FX prefab was never created on clients.
    /// The lightning is driven by the level's own timer chain (FX_ZoneAnim_Lightning), which runs on every peer.</para>
    /// <para>Fix: inside the host-only spawners (event locator spawner, UT_SPT_Spawner) a last-resort SpawnRouting
    /// handler announces objects nobody else replicates if they are presentation only (no GameEntity, item, prop,
    /// clickable, handhold, saveable object or replicated object inside). Clients instantiate the same prefab under the
    /// same static parent (locator) or at the same level-local pose; it then runs its own Start/OnEnable effects on that
    /// machine, so screen flash / shake / UI effects hit each player locally and explosions damage each peer's own
    /// player (Explosions "ambient"). The host's destroy is mirrored. Gated spawners (UT_RadiusSpawner, UT_ObjectSpawner,
    /// UT_TriggerSpawner...) already instantiate their decoration on every peer and are not routed here.</para>
    /// Disable with <c>-ct-no-worldfx</c> (dev: before/after comparisons).
    /// </summary>
    public sealed class WorldFxModule : CtModule
    {
        public override string Name => "WorldFx";
        public override int Order => 35;

        public override void Init()
        {
            foreach (var a in Environment.GetCommandLineArgs())
                if (string.Equals(a, "-ct-no-worldfx", StringComparison.OrdinalIgnoreCase)) WorldFxSpawns.Disabled = true;
            WorldFxSpawns.Init();
        }

        public override void OnSceneLoaded(string sceneName) => WorldFxSpawns.Clear();
        public override void OnSessionEnded(string reason) => WorldFxSpawns.Clear();
    }

    /// <summary>Host → clients: instantiate presentation prefab <see cref="Prefab"/> (handle <see cref="Handle"/>).</summary>
    [NetMessage(MsgIds.InteractBase + 60, HostOnly = true, RateLimit = 60)]
    public struct WorldFxSpawnMsg : INetMessage
    {
        public uint Handle;
        public string Prefab;
        public ushort Children;      // child transform count: disambiguates prefabs with the same name
        public NetId Parent;         // static parent (locator), or None
        public ushort Level;         // level instance of the pose when there is no static parent
        public Vector3 Pos;          // parent-local or level-local
        public Quaternion Rot;
        public Vector3 Scale;        // local scale

        public void Write(BitWriter w)
        {
            w.WriteVarUInt(Handle); w.WriteString(Prefab ?? "", 128); w.WriteVarUInt(Children);
            Parent.Write(w); w.WriteVarUInt(Level); w.WriteVector3(Pos); w.WriteRotation(Rot); w.WriteVector3(Scale);
        }

        public void Read(BitReader r)
        {
            Handle = r.ReadVarUInt(); Prefab = r.ReadString(128); Children = (ushort)Mathf.Min(r.ReadVarUInt(), ushort.MaxValue);
            Parent = NetId.Read(r); Level = (ushort)Mathf.Min(r.ReadVarUInt(), ushort.MaxValue); Pos = r.ReadVector3(); Rot = r.ReadRotation(); Scale = r.ReadVector3();
        }
    }

    /// <summary>Host → clients: the host's copy of world FX <see cref="Handle"/> was destroyed.</summary>
    [NetMessage(MsgIds.InteractBase + 61, HostOnly = true, RateLimit = 60)]
    public struct WorldFxDespawnMsg : INetMessage
    {
        public uint Handle;
        public void Write(BitWriter w) => w.WriteVarUInt(Handle);
        public void Read(BitReader r) => Handle = r.ReadVarUInt();
    }

    /// <summary>Host-side marker: mirrors the destroy of a replayed FX object.</summary>
    public sealed class WorldFxHostMark : MonoBehaviour
    {
        public uint Handle;
        private void OnDestroy()
        {
            if (Net.IsHost && Handle != 0) Net.Send(new WorldFxDespawnMsg { Handle = Handle }, Target.Others);
        }
    }

    public static class WorldFxSpawns
    {
        internal static bool Disabled;
        [ThreadStatic] private static int _hostOnlyScope;
        private static readonly HashSet<GameObject> _marked = new HashSet<GameObject>();
        private static readonly Dictionary<uint, GameObject> _clientCopies = new Dictionary<uint, GameObject>();
        private static Dictionary<string, List<GameObject>> _prefabs;
        private static uint _next;
        public static int Sent, Spawned, Despawned, Rejected, Missing;
        public static string Last = "-";

        internal static void Init()
        {
            SpawnRouting.Register(900, Route);
            Net.On<WorldFxSpawnMsg>(OnSpawn);
            Net.On<WorldFxDespawnMsg>(OnDespawn);
        }

        internal static void Clear()
        {
            _marked.Clear();
            _clientCopies.Clear();
            _prefabs = null;
        }

        /// <summary>A host-only spawner runs: what it instantiates is not created on clients by anything else.</summary>
        internal static void EnterHostOnly() => _hostOnlyScope++;
        internal static void ExitHostOnly() { if (_hostOnlyScope > 0) _hostOnlyScope--; }
        internal static bool InHostOnly => _hostOnlyScope > 0;

        /// <summary>SpawnCapture queues spawns and announces them at the end of the frame: remember the scope.</summary>
        internal static void NoteQueued(GameObject go) { if (_hostOnlyScope > 0 && go != null) _marked.Add(go); }

        /// <summary>Last-resort SpawnRouting handler (host).</summary>
        private static bool Route(GameObject go)
        {
            if (Disabled || go == null || !Net.IsHost) return false;
            bool hostOnly = _marked.Remove(go) || _hostOnlyScope > 0;
            if (!hostOnly) return false;
            if (!PresentationOnly(go, out string why))
            {
                Rejected++;
                CtLog.Debug($"[WorldFx] not replayed: {go.name} ({why})");
                return false;
            }
            var msg = new WorldFxSpawnMsg
            {
                Handle = ++_next,
                Prefab = CleanName(go.name),
                Children = (ushort)Mathf.Min(CountChildren(go.transform), ushort.MaxValue),
                Scale = go.transform.localScale,
            };
            var parent = go.transform.parent;
            if (parent != null && StaticIds.TryGet(parent, out var pid) && pid.IsStatic)
            {
                msg.Parent = pid;
                msg.Pos = go.transform.localPosition;
                msg.Rot = go.transform.localRotation;
            }
            else
            {
                msg.Parent = NetId.None;
                msg.Level = LevelSpace.ToLocal(go.transform.position, out var local);
                msg.Pos = local;
                msg.Rot = LevelSpace.RotToLocal(msg.Level, go.transform.rotation);
            }
            go.AddComponent<WorldFxHostMark>().Handle = msg.Handle;
            Net.Send(msg, Target.Others);
            Sent++;
            Last = $"sent {msg.Prefab}#{msg.Handle}";
            CtLog.Info($"[WorldFx] replaying host-only spawn {msg.Prefab} #{msg.Handle} on clients ({(msg.Parent.IsNone ? "level " + msg.Level : "parent " + msg.Parent)})");
            return true;
        }

        /// <summary>No simulated / interactive / saved state inside: safe to run as an independent local copy.</summary>
        internal static bool PresentationOnly(GameObject go, out string why)
        {
            why = null;
            if (go.GetComponentInChildren<GameEntity>(true) != null) why = "GameEntity";
            else if (go.GetComponentInChildren<Item_Object>(true) != null) why = "item";
            else if (go.GetComponentInChildren<Clickable>(true) != null) why = "clickable/handhold/prop";
            else if (go.GetComponentInChildren<SaveableObject>(true) != null) why = "saveable";
            else if (go.GetComponentInChildren<NetObject>(true) != null) why = "replicated";
            return why == null;
        }

        private static string CleanName(string n)
        {
            if (string.IsNullOrEmpty(n)) return "";
            int i = n.IndexOf("(Clone)", StringComparison.Ordinal);
            return (i >= 0 ? n.Substring(0, i) : n).Trim();
        }

        private static int CountChildren(Transform t)
        {
            int n = 0;
            for (int i = 0; i < t.childCount; i++) n += 1 + CountChildren(t.GetChild(i));
            return n;
        }

        // ------------------------------------------------------------------ client

        private static void OnSpawn(WorldFxSpawnMsg m, MessageContext ctx)
        {
            if (!Net.IsClient || !ctx.FromHost || Disabled) return;
            var prefab = FindPrefab(m.Prefab, m.Children);
            if (prefab == null) { Missing++; CtLog.Warn($"[WorldFx] host FX prefab '{m.Prefab}' not found here"); return; }
            Transform parent = null;
            Vector3 pos; Quaternion rot;
            if (!m.Parent.IsNone)
            {
                if (!StaticIds.TryResolve(m.Parent, out parent) || parent == null) { Missing++; CtLog.Debug($"[WorldFx] parent {m.Parent} of {m.Prefab} not loaded"); return; }
                pos = parent.TransformPoint(m.Pos);
                rot = parent.rotation * m.Rot;
            }
            else
            {
                if (!LevelSpace.TryToWorld(m.Level, m.Pos, out pos)) { Missing++; return; }
                rot = LevelSpace.RotToWorld(m.Level, m.Rot);
            }
            GameObject go;
            using (Net.Suppress())
                go = parent != null ? Object.Instantiate(prefab, pos, rot, parent) : Object.Instantiate(prefab, pos, rot);
            if (go == null) return;
            go.transform.localScale = m.Scale;
            _clientCopies[m.Handle] = go;
            Spawned++;
            Last = $"spawned {m.Prefab}#{m.Handle}";
            CtLog.Info($"[WorldFx] host-only spawn {m.Prefab} #{m.Handle} played here at {pos}");
        }

        private static void OnDespawn(WorldFxDespawnMsg m, MessageContext ctx)
        {
            if (!Net.IsClient || !ctx.FromHost) return;
            if (!_clientCopies.TryGetValue(m.Handle, out var go)) return;
            _clientCopies.Remove(m.Handle);
            if (go != null) { Object.Destroy(go); Despawned++; }
        }

        /// <summary>Prefab (asset, not a scene object) by name; the child count picks among equally named ones.</summary>
        private static GameObject FindPrefab(string name, int children)
        {
            if (string.IsNullOrEmpty(name)) return null;
            for (int pass = 0; pass < 2; pass++)
            {
                if (_prefabs == null || pass == 1)
                {
                    _prefabs = new Dictionary<string, List<GameObject>>();
                    foreach (var g in Resources.FindObjectsOfTypeAll<GameObject>())
                    {
                        if (g == null || g.scene.IsValid() || g.transform.parent != null) continue;
                        if (!_prefabs.TryGetValue(g.name, out var l)) _prefabs[g.name] = l = new List<GameObject>();
                        l.Add(g);
                    }
                }
                if (_prefabs.TryGetValue(name, out var list) && list.Count > 0)
                {
                    foreach (var g in list) if (g != null && CountChildren(g.transform) == children) return g;
                    foreach (var g in list) if (g != null) return g;
                }
            }
            return null;
        }

        public static string Describe() => $"worldfx sent {Sent} spawned {Spawned} despawned {Despawned} rejected {Rejected} missing {Missing} last {Last}{(Disabled ? " (DISABLED)" : "")}";
    }

    /// <summary>Host-only spawner (session event locator spawner): its spawns exist only on the host unless routed.</summary>
    [HarmonyPatch(typeof(SessionEventModule_LocatorSpawner), nameof(SessionEventModule_LocatorSpawner.Spawn))]
    internal static class WorldFxScope_LocatorSpawner
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(out bool __state) { __state = Net.IsHost; if (__state) WorldFxSpawns.EnterHostOnly(); }
        private static Exception Finalizer(bool __state, Exception __exception) { if (__state) WorldFxSpawns.ExitHostOnly(); return __exception; }
    }

    /// <summary>Host-only spawner (UT_SPT_Spawner, skipped on clients by the Entities spawner patch).</summary>
    [HarmonyPatch(typeof(UT_SPT_Spawner), nameof(UT_SPT_Spawner.Spawn), new[] { typeof(string) })]
    internal static class WorldFxScope_SptSpawner
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(out bool __state) { __state = Net.IsHost; if (__state) WorldFxSpawns.EnterHostOnly(); }
        private static Exception Finalizer(bool __state, Exception __exception) { if (__state) WorldFxSpawns.ExitHostOnly(); return __exception; }
    }
}
