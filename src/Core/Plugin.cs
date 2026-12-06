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
    [BepInIncompatibility("shenxl.MultiPlayerMod")]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "climbtogether.coop";
        public const string Name = "ClimbTogether";
        public const string Version = ModVersion.Value;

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
                ConfigKeys.Use(Config);
                CtConfig.Bind();
                BuildInfo.Init();
                int msgs = MessageRegistry.ScanAssembly(typeof(Plugin).Assembly);
                CtLog.Info($"{Name} {Version} — game build {BuildInfo.GameMvid}, {msgs} message types, schema {MessageRegistry.SchemaHash():X8}");

                Harmony = new Harmony(Guid);
                NoLeaderboards.Apply(Harmony);
                PatchVerifier.PatchAll(Harmony, typeof(Plugin).Assembly);

                ModuleHost.Discover(typeof(Plugin).Assembly);
                ModuleHost.InitAll();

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

    public static class BuildInfo
    {
        public static string GameMvid { get; private set; } = "unknown";
        public static string ModVersion => Plugin.Version;

        internal static void Init()
        {
            try { GameMvid = typeof(ENT_Player).Assembly.ManifestModule.ModuleVersionId.ToString("N"); }
            catch (Exception e) { CtLog.Warn("Could not read game MVID: " + e.Message); }
        }
    }
}
