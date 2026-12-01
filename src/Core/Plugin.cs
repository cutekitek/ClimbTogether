using System;
using BepInEx;
using BepInEx.Logging;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ClimbTogether
{
    [BepInPlugin(Guid, Name, Version)]
    [BepInIncompatibility("shenxl.MultiPlayerMod")] // WhiteKnuckleTogether: patches the same systems; never load both
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "climbtogether.coop";
        public const string Name = "ClimbTogether";
        public const string Version = "0.3.10";

        internal static ManualLogSource Log;
        internal static Plugin Instance;
        internal static Harmony Harmony;

        private void Awake()
        {
            Instance = this;
            Log = Logger;
            CtLog.InfoSink = s => Log.LogInfo(s);
            CtLog.WarnSink = s => Log.LogWarning(s);
            CtLog.ErrorSink = s => Log.LogError(s);
            CtLog.DebugSink = s => Log.LogDebug(s);
            Net.UnityTimeFallback = () => Time.realtimeSinceStartupAsDouble;

            try
            {
                CtConfig.Bind(Config);
                BuildInfo.Init();
                int msgs = MessageRegistry.ScanAssembly(typeof(Plugin).Assembly);
                CtLog.Info($"{Name} {Version} — game build {BuildInfo.GameMvid}, {msgs} message types, schema {MessageRegistry.SchemaHash():X8}");

                Harmony = new Harmony(Guid);
                NoLeaderboards.Apply(Harmony); // first and on its own: never upload a run played with this mod
                PatchVerifier.PatchAll(Harmony, typeof(Plugin).Assembly);

                ModuleHost.Discover(typeof(Plugin).Assembly);
                ModuleHost.InitAll();

                // Runner lives on its own persistent object so it survives scene reloads (RestartScene reloads Game-Main).
                var go = new GameObject("ClimbTogether.Runner");
                DontDestroyOnLoad(go);
                go.hideFlags = HideFlags.HideAndDontSave;
                go.AddComponent<Runner>();
                SceneManager.sceneLoaded += (scene, mode) => ModuleHost.SceneLoaded(scene.name);
            }
            catch (Exception e)
            {
                CtLog.Error("ClimbTogether failed to initialise", e);
            }
        }
    }

    /// <summary>Drives modules and the replicator from Unity's loop.</summary>
    internal sealed class Runner : MonoBehaviour
    {
        private void Update()
        {
            ModuleHost.Update();
            try { Replicator.Tick(); } catch (Exception e) { CtLog.Error("Replicator.Tick", e); }
        }

        private void FixedUpdate() => ModuleHost.FixedUpdate();
        private void LateUpdate() => ModuleHost.LateUpdate();
        private void OnGUI() => ModuleHost.OnGUI();
    }

    /// <summary>Version fingerprints exchanged in the handshake.</summary>
    public static class BuildInfo
    {
        /// <summary>Assembly-CSharp MVID: changes with every game build.</summary>
        public static string GameMvid { get; private set; } = "unknown";
        public static string ModVersion => Plugin.Version;

        internal static void Init()
        {
            try { GameMvid = typeof(ENT_Player).Assembly.ManifestModule.ModuleVersionId.ToString("N"); }
            catch (Exception e) { CtLog.Warn("Could not read game MVID: " + e.Message); }
        }
    }
}
