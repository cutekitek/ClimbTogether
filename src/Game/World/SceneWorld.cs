using System.Collections.Generic;
using ClimbTogether.Networking;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ClimbTogether.Game.World
{
    internal static class SceneWorld
    {
        public const ushort Base = 0xFE00;
        public const int Max = 0x180;

        private sealed class Root
        {
            public Transform T;
            public ushort Id;
            public List<Transform> List;
            public uint Hash;
        }

        private static readonly List<Root> _roots = new List<Root>();
        private static readonly List<ushort> _levels = new List<ushort>();
        private static string _scene;

        public static bool Indexed { get; private set; }

        public static bool Applies =>
            (WorldLoader.instance == null || WorldLoader.instance.isDebugWorld) && CL_GameManager.gMan != null && NetScene.IsGameplay && !RunLifecycle.IsMenuGamemode()
            && SceneManager.GetActiveScene().name == _scene;

        internal static void SceneLoaded(string sceneName)
        {
            Forget();
            _roots.Clear();
            _scene = null;
            var scene = SceneManager.GetSceneByName(sceneName);
            if (!scene.IsValid() || !scene.isLoaded || !NetScene.IsGameplay) return;
            if (WorldLoader.instance != null && !WorldLoader.instance.isDebugWorld) return;
            _scene = sceneName;
            var used = new HashSet<ushort>();
            var seen = new Dictionary<string, int>();
            foreach (var go in scene.GetRootGameObjects())
            {
                if (go == null || go.name.StartsWith("CT_")) continue;
                seen.TryGetValue(go.name, out int dup);
                seen[go.name] = dup + 1;
                if (go.GetComponentInChildren<ENT_Player>(true) != null || go.GetComponentInChildren<CL_GameManager>(true) != null) continue;
                if (used.Count >= Max) break;
                uint h = 2166136261;
                foreach (char c in go.name) h = (h ^ c) * 16777619;
                h = (h ^ (uint)dup) * 16777619;
                ushort id = (ushort)(Base + h % Max);
                while (!used.Add(id)) id = (ushort)(Base + (id - Base + 1) % Max);
                var list = StaticIds.Snapshot(go.transform, out uint hash);
                _roots.Add(new Root { T = go.transform, Id = id, List = list, Hash = hash });
            }
        }

        internal static void Tick()
        {
            if (Indexed || !Net.Active || _roots.Count == 0 || !Applies) return;
            Index();
        }

        private static void Index()
        {
            Indexed = true;
            int n = 0;
            foreach (var r in _roots)
            {
                if (r.T == null) continue;
                LevelSpace.Register(r.Id, r.T);
                StaticIds.IndexLevel(r.Id, r.T, r.List, r.Hash);
                _levels.Add(r.Id);
                if (Net.IsClient) LevelChain.PendingHashes.Add((r.Id, r.Hash));
                CtLog.Debug($"[World] scene root {r.T.name} indexed as level {r.Id:X4} hash {r.Hash:X8}");
                n++;
            }
            CtLog.Info($"[World] scene '{_scene}' has no generated levels: indexed {n} scene roots as static levels");
            if (Net.IsClient) RunLifecycle.OnClientSceneWorldIndexed();
        }

        internal static void Forget()
        {
            foreach (var id in _levels)
            {
                StaticIds.Forget(id);
                LevelSpace.Unregister(id);
            }
            _levels.Clear();
            Indexed = false;
        }
    }
}
