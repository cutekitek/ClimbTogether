using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ClimbTogether.Game.Interact
{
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

    [NetMessage(MsgIds.InteractBase + 60, HostOnly = true, RateLimit = 60)]
    public struct WorldFxSpawnMsg : INetMessage
    {
        public uint Handle;
        public string Prefab;
        public ushort Children;
        public NetId Parent;
        public ushort Level;
        public Vector3 Pos;
        public Quaternion Rot;
        public Vector3 Scale;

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

    [NetMessage(MsgIds.InteractBase + 61, HostOnly = true, RateLimit = 60)]
    public struct WorldFxDespawnMsg : INetMessage
    {
        public uint Handle;
        public void Write(BitWriter w) => w.WriteVarUInt(Handle);
        public void Read(BitReader r) => Handle = r.ReadVarUInt();
    }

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

        internal static void EnterHostOnly() => _hostOnlyScope++;
        internal static void ExitHostOnly() { if (_hostOnlyScope > 0) _hostOnlyScope--; }
        internal static bool InHostOnly => _hostOnlyScope > 0;

        internal static void NoteQueued(GameObject go) { if (_hostOnlyScope > 0 && go != null) _marked.Add(go); }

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

    [HarmonyPatch(typeof(SessionEventModule_LocatorSpawner), nameof(SessionEventModule_LocatorSpawner.Spawn))]
    internal static class WorldFxScope_LocatorSpawner
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(out bool __state) { __state = Net.IsHost; if (__state) WorldFxSpawns.EnterHostOnly(); }
        private static Exception Finalizer(bool __state, Exception __exception) { if (__state) WorldFxSpawns.ExitHostOnly(); return __exception; }
    }

    [HarmonyPatch(typeof(UT_SPT_Spawner), nameof(UT_SPT_Spawner.Spawn), new[] { typeof(string) })]
    internal static class WorldFxScope_SptSpawner
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(out bool __state) { __state = Net.IsHost; if (__state) WorldFxSpawns.EnterHostOnly(); }
        private static Exception Finalizer(bool __state, Exception __exception) { if (__state) WorldFxSpawns.ExitHostOnly(); return __exception; }
    }
}
