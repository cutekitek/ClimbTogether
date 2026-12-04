using System;
using System.Collections;
using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ClimbTogether.Game.World
{
    /// <summary>
    /// Host-driven run lifecycle.
    /// <list type="bullet">
    /// <item>Start / restart: every run start on the host (CL_GameManager.InitializeGlobals, whatever triggered the scene
    /// load: menu, restart, console, dev autoplay) captures a <see cref="SessionConfig"/> and sends RunStart to every
    /// client, which loads the same gamemode scene with the host's seed and settings.</item>
    /// <item>Join-in-progress: a peer that joins (or asks) while the host is in a run gets RunStart with the host's
    /// current chain; when its world is built it reports WorldReady and the host runs JoinSync.SendTo(peer).</item>
    /// <item>Return to menu: the host loading Main-Menu sends everyone back.</item>
    /// <item>Clients cannot start or restart runs themselves (RestartScene / Ctrl+; / LoadScene are blocked).</item>
    /// </list>
    /// </summary>
    public static class RunLifecycle
    {
        public const string MenuScene = "Main-Menu";

        // ---- host ----
        public static bool HostRunActive { get; private set; }
        public static uint RunId { get; private set; }
        public static SessionConfig HostConfig { get; private set; }
        internal static readonly HashSet<byte> Followers = new HashSet<byte>();
        internal static readonly HashSet<byte> Ready = new HashSet<byte>();
        private static SessionConfig _capturing;
        private static bool _hostSelfInGame;

        // ---- client ----
        /// <summary>Client: the host run this client is loading/playing (null when not following a run).</summary>
        public static SessionConfig ClientConfig { get; private set; }
        public static bool ClientFollowing { get; private set; }
        public static bool ClientWorldBuilt { get; private set; }
        public static bool ClientStarted { get; internal set; }
        private static bool _clientAlreadyRunning;
        private static float _clientBuiltAt;
        private static bool _menuByHost;
        private static float _strayRunSince = -1f;
        private static float _noStrayUntil;
        private static bool _clientReleaseReceived;

        /// <summary>For the UI: a client in a session must not start runs from the menu (the host does).</summary>
        public static bool LocalMayStartRun => !Net.IsClient;

        /// <summary>UI hook: a client at the menu asks to (re)join the host's current run.</summary>
        public static void RequestJoinHostRun() { if (Net.IsClient) Net.Send(new RequestRunMsg(), Target.Host); }

        internal static void Init()
        {
            Net.On<RunStartMsg>(OnRunStart);
            Net.On<WorldReadyMsg>(OnWorldReady);
            Net.On<PeerStatusMsg>(OnPeerStatus);
            Net.On<StartReleaseMsg>(OnStartRelease);
            Net.On<ReturnToMenuMsg>(OnReturnToMenu);
            Net.On<RequestRunMsg>(OnRequestRun);
            Net.On<ClientLeftRunMsg>(OnClientLeftRun);
            Net.On<RunWinMsg>(OnRunWin);
            Net.On<WinRequestMsg>(OnWinRequest);
            JoinSync.Completed += () =>
            {
                if (Net.IsClient && ClientFollowing && _clientAlreadyRunning) StartGate.Release("join sync complete");
            };
        }

        // =============================================================== host

        internal static void HostBeginRun(SessionConfig cfg)
        {
            RunId++;
            cfg.RunId = RunId;
            HostConfig = cfg;
            HostRunActive = true;
            _hostSelfInGame = false;
            Followers.Clear();
            Ready.Clear();
            SetInGame(Net.LocalPeer, false);
            SessionPause.HostRunStarted();
            int n = 0;
            foreach (var p in Net.Peers) if (!p.IsLocal) { SendRunStart(p.Id); n++; }
            if (n > 0) StartGate.Arm(); else StartGate.Reset();
            CtLog.Info($"[World] host run started: {cfg} ({n} clients following)");
        }

        internal static void SendRunStart(byte peer)
        {
            if (!Net.IsHost || HostConfig == null) return;
            WorldModule.HostPublishNow();
            var wl = WorldLoader.instance;
            var initial = wl != null ? LevelChain.HostSnapshot(wl) : null;
            var msg = new RunStartMsg
            {
                Config = HostConfig,
                AlreadyRunning = !StartGate.Holding,
                Initial = initial != null && initial.Entries.Count > 0 ? initial : null,
            };
            Net.Send(msg, Target.ToPeer(peer));
            Followers.Add(peer);
            Ready.Remove(peer);
            SetInGame(peer, false);
            CtLog.Info($"[World] RunStart -> peer {peer} (run {RunId}, {(msg.Initial?.Entries.Count ?? 0)} levels, running={msg.AlreadyRunning})");
        }

        private static void OnWorldReady(WorldReadyMsg m, MessageContext ctx)
        {
            if (!Net.IsHost || !HostRunActive || m.RunId != RunId || !Followers.Contains(ctx.Sender)) return;
            if (!Ready.Add(ctx.Sender)) return;
            SetInGame(ctx.Sender, true);
            CtLog.Info($"[World] peer {ctx.Sender} world ready; sending join sync");
            JoinSync.SendTo(ctx.Sender);
        }

        private static void OnRequestRun(RequestRunMsg m, MessageContext ctx)
        {
            if (!Net.IsHost || ctx.Sender == NetConst.HostPeer) return;
            if (HostRunActive) SendRunStart(ctx.Sender);
        }

        private static void OnClientLeftRun(ClientLeftRunMsg m, MessageContext ctx)
        {
            if (!Net.IsHost) return;
            Followers.Remove(ctx.Sender);
            Ready.Remove(ctx.Sender);
            SetInGame(ctx.Sender, false);
        }

        private static void OnWinRequest(WinRequestMsg m, MessageContext ctx)
        {
            if (!Net.IsHost || !HostRunActive || m.RunId != RunId || !Ready.Contains(ctx.Sender)) return;
            var gm = CL_GameManager.gMan;
            if (gm == null || CL_GameManager.runHasEnded) return;
            CtLog.Info($"[World] peer {ctx.Sender} reached the win condition");
            gm.Win(); // host postfix broadcasts RunWin
        }

        internal static void HostUpdate()
        {
            if (!Net.IsHost) return;
            if (HostRunActive && !_hostSelfInGame && WorldLoader.isLoaded && WorldLoader.instance != null)
            {
                _hostSelfInGame = true;
                SetInGame(Net.LocalPeer, true);
            }
            if (StartGate.Holding)
            {
                bool all = WorldLoader.isLoaded;
                foreach (var p in Followers) if (!Ready.Contains(p)) { all = false; break; }
                if (all || StartGate.Elapsed > 30f)
                {
                    StartGate.Release(all ? "all peers loaded" : "timeout waiting for peers");
                    Net.Send(new StartReleaseMsg { RunId = RunId }, Target.Others);
                }
            }
        }

        internal static void HostSceneLoaded(string scene)
        {
            if (!Net.IsHost || scene != MenuScene || !HostRunActive) return;
            HostRunActive = false;
            Net.Send(new ReturnToMenuMsg { RunId = RunId }, Target.Others);
            foreach (var p in Followers) SetInGame(p, false);
            Followers.Clear(); Ready.Clear();
            SetInGame(Net.LocalPeer, false);
            StartGate.Reset();
            CtLog.Info("[World] host returned to the menu");
        }

        internal static void HostSessionStarted()
        {
            if (CL_GameManager.gMan == null || WorldLoader.instance == null || IsMenuGamemode()) return;
            // Hosting from inside a run: the current run becomes the session's run.
            var cfg = _lastConfig ?? new SessionConfig();
            HostBeginRun(cfg);
            StartGate.Reset();
        }

        internal static void PeerJoined(NetPeerInfo p)
        {
            if (Net.IsHost && HostRunActive && !p.IsLocal) SendRunStart(p.Id);
        }

        internal static void PeerLeft(NetPeerInfo p)
        {
            Followers.Remove(p.Id);
            Ready.Remove(p.Id);
        }

        private static void SetInGame(byte peer, bool inGame)
        {
            var info = Net.GetPeer(peer);
            if (info != null) info.InGame = inGame;
            if (Net.IsHost) Net.Send(new PeerStatusMsg { Peer = peer, InGame = inGame }, Target.Others);
        }

        private static void OnPeerStatus(PeerStatusMsg m, MessageContext ctx)
        {
            if (!ctx.FromHost) return;
            var info = Net.GetPeer(m.Peer);
            if (info != null) info.InGame = m.InGame;
        }

        // =============================================================== client

        /// <summary>The main menu runs as its own gamemode (GM_MainMenu, scene Main-Menu); it is never a session run.</summary>
        internal static bool IsMenuGamemode()
        {
            var gm = CL_GameManager.gamemode;
            if (gm != null && (gm.name == "GM_MainMenu" || gm.gamemodeScene == MenuScene)) return true;
            return SceneManager.GetActiveScene().name == MenuScene && (gm == null || gm.gamemodeScene == MenuScene);
        }

        private static RunStartMsg? _deferredRunStart;
        private static float _deferredSince;

        /// <summary>Retries a RunStart that arrived before CL_AssetManager's databases were loaded (boot/intro scenes).</summary>
        internal static void RetryDeferredRunStart()
        {
            if (_deferredRunStart == null || !Net.IsClient) { _deferredRunStart = null; return; }
            if (!AssetsReady()) { if (Time.realtimeSinceStartup - _deferredSince > 120f) { CtLog.Error("[World] gave up waiting for game assets to follow the host run"); _deferredRunStart = null; } return; }
            var m = _deferredRunStart.Value; _deferredRunStart = null;
            OnRunStart(m, new MessageContext(NetConst.HostPeer, Net.Time, Delivery.Reliable));
        }

        private static bool AssetsReady()
        {
            try { return HarmonyLib.AccessTools.Field(typeof(CL_AssetManager), "databases")?.GetValue(null) is System.Collections.ICollection c && c.Count > 0; }
            catch { return false; }
        }

        private static void OnRunStart(RunStartMsg m, MessageContext ctx)
        {
            if (!Net.IsClient || !ctx.FromHost || m.Config == null) return;
            if (!AssetsReady()) { _deferredRunStart = m; _deferredSince = Time.realtimeSinceStartup; CtLog.Info("[World] host run start received during boot; will follow once game assets are loaded"); return; }
            var cfg = m.Config;
            var gm = CL_AssetManager.GetGamemodeAsset(cfg.GamemodeAsset);
            if (gm == null) gm = CL_AssetManager.GetGamemodeAsset(cfg.GamemodeName);
            if (gm == null)
            {
                CtLog.Error($"[World] host gamemode '{cfg.GamemodeName}' ({cfg.GamemodeAsset}) is not available here (content mismatch)");
                return;
            }
            ClientConfig = cfg;
            ClientFollowing = true;
            ClientWorldBuilt = false;
            ClientStarted = false;
            _clientAlreadyRunning = m.AlreadyRunning;
            _menuByHost = false;
            _strayRunSince = -1f;
            _clientReleaseReceived = false;
            LevelChain.Pending.Clear();
            // The old run's world stays loaded until LoadScene takes effect (next frame, longer from the end screen).
            // Without this, ClientDriveChunks fed the new run's first chain chunk into that old WorldLoader (seen after
            // a host restart: "duplicate level id 1", the new world never built, start gate held until the host's 30 s
            // timeout and the player stood in an empty world the host could not place its avatar in).
            LevelChain.HoldForNewWorld = true;   // cleared by the new scene's WorldLoader.Awake (LevelChain.ClearAll)
            if (m.Initial != null && m.Initial.Entries.Count > 0) LevelChain.Pending.Add((m.Initial, Time.realtimeSinceStartup));
            foreach (var (run, chunk) in WorldModule.EarlyChunks)
                if (run == cfg.RunId && chunk.Entries.Count > 0) LevelChain.Pending.Add((chunk, Time.realtimeSinceStartup));
            WorldModule.EarlyChunks.Clear();
            FlagSync.ResetClient();
            StartGate.Reset();

            CL_GameManager.gamemode = gm;
            var args = GameAccess.GamemodeArgs;
            if (args != null) { args.Clear(); args.AddRange(cfg.Args); }
            GameAccess.SetPresetSeed(cfg.Seed);
            CL_SaveManager.loadSessionSaveOnLoad = false;
            CL_SaveManager.isSavedRun = false;
            CtLog.Info($"[World] following host run: {cfg}; loading scene {gm.gamemodeScene} ({(m.Initial?.Entries.Count ?? 0)} levels already built, running={m.AlreadyRunning})");
            SceneManager.LoadScene(gm.gamemodeScene);
        }

        internal static void OnClientWorldBuilt()
        {
            ClientWorldBuilt = true;
            _clientBuiltAt = Time.realtimeSinceStartup;
            var me = Net.GetPeer(Net.LocalPeer);
            if (me != null) me.InGame = true;
            Net.Send(new WorldReadyMsg { RunId = ClientConfig?.RunId ?? 0 }, Target.Host);
            CtLog.Info("[World] world built from the host chain; reported ready");
        }

        private static void OnStartRelease(StartReleaseMsg m, MessageContext ctx)
        {
            if (!ctx.FromHost || ClientConfig == null || m.RunId != ClientConfig.RunId) return;
            _clientReleaseReceived = true; // may arrive before this client armed its gate (host timed out)
            StartGate.Release("host released the start");
        }

        private static void OnReturnToMenu(ReturnToMenuMsg m, MessageContext ctx)
        {
            if (!ctx.FromHost) return;
            _menuByHost = true;
            _noStrayUntil = Time.realtimeSinceStartup + 10f;
            ClientFollowing = false;
            ClientConfig = null;
            StartGate.Reset();
            if (SceneManager.GetActiveScene().name != MenuScene)
            {
                CtLog.Info("[World] host returned to the menu; following");
                CL_GameManager.gamemode = null;
                SceneManager.LoadScene(MenuScene);
            }
        }

        private static void OnRunWin(RunWinMsg m, MessageContext ctx)
        {
            if (!ctx.FromHost || ClientConfig == null || m.RunId != ClientConfig.RunId) return;
            var gm = CL_GameManager.gMan;
            if (gm == null || CL_GameManager.runHasEnded) return;
            using (Net.Suppress()) gm.Win();
        }

        internal static void ClientAbortToMenu(string reason)
        {
            CtLog.Warn("[World] leaving the run: " + reason);
            uint run = ClientConfig?.RunId ?? 0;
            _noStrayUntil = Time.realtimeSinceStartup + 10f;
            ClientFollowing = false;
            ClientConfig = null;
            StartGate.Reset();
            if (Net.IsClient) Net.Send(new ClientLeftRunMsg { RunId = run }, Target.Host);
            if (SceneManager.GetActiveScene().name != MenuScene)
            {
                CL_GameManager.gamemode = null;
                SceneManager.LoadScene(MenuScene);
            }
        }

        internal static void ClientSceneLoaded(string scene)
        {
            if (!Net.IsClient) return;
            if (scene == MenuScene)
            {
                if (ClientFollowing && !_menuByHost)
                {
                    // The client went to the menu by itself (pause menu, end screen): it left the run.
                    Net.Send(new ClientLeftRunMsg { RunId = ClientConfig?.RunId ?? 0 }, Target.Host);
                    ClientFollowing = false;
                    ClientConfig = null;
                }
                _menuByHost = false;
                _strayRunSince = -1f;
                var me = Net.GetPeer(Net.LocalPeer);
                if (me != null) me.InGame = false;
            }
        }

        internal static void ClientUpdate()
        {
            if (!Net.IsClient) return;
            // A run started locally without the host (e.g. the gamemode screen): ask for the host's run, else leave.
            if (!ClientFollowing && CL_GameManager.gMan != null && Time.realtimeSinceStartup > _noStrayUntil && SceneManager.GetActiveScene().name != MenuScene)
            {
                if (_strayRunSince < 0f)
                {
                    _strayRunSince = Time.realtimeSinceStartup;
                    CtLog.Warn("[World] clients cannot start runs; asking the host for its run");
                    Net.Send(new RequestRunMsg(), Target.Host);
                }
                else if (Time.realtimeSinceStartup - _strayRunSince > 8f)
                {
                    _strayRunSince = -1f;
                    ClientAbortToMenu("the host is not in a run");
                }
            }
            // Join-in-progress fallback: release the start freeze even if the join sync never completes.
            if (StartGate.Holding && _clientAlreadyRunning && ClientWorldBuilt && Time.realtimeSinceStartup - _clientBuiltAt > 15f)
                StartGate.Release("join sync timeout");
            if (StartGate.Holding && StartGate.Elapsed > 120f) StartGate.Release("start timeout");
        }

        internal static void SessionEnded()
        {
            bool wasFollowing = ClientFollowing;
            HostRunActive = false;
            Followers.Clear(); Ready.Clear();
            ClientFollowing = false;
            ClientConfig = null;
            ClientWorldBuilt = false;
            StartGate.Reset();
            LevelChain.Pending.Clear();
            if (wasFollowing && SceneManager.GetActiveScene().name != MenuScene)
            {
                CtLog.Info("[World] session ended: returning to the menu");
                CL_GameManager.gamemode = null;
                SceneManager.LoadScene(MenuScene);
            }
        }

        // =============================================================== InitializeGlobals / Start hooks

        private static SessionConfig _lastConfig;

        internal static void InitializeGlobalsPrefix(CL_GameManager gm)
        {
            _capturing = SessionConfig.CaptureBeforeInit(gm);
            if (!Net.Active) return;
            // Sessions never resume a single-player session save; the host may continue a co-op save (CoopSaves).
            if (!(Net.IsHost && CoopSaves.ContinueLoading))
            {
                CL_SaveManager.loadSessionSaveOnLoad = false;
                CL_SaveManager.isSavedRun = false;
            }
            if (Net.IsClient && ClientFollowing && ClientConfig != null)
            {
                var gmAsset = CL_AssetManager.GetGamemodeAsset(ClientConfig.GamemodeAsset);
                if (gmAsset != null) CL_GameManager.gamemode = gmAsset;
                var args = GameAccess.GamemodeArgs;
                if (args != null) { args.Clear(); args.AddRange(ClientConfig.Args); }
                GameAccess.SetPresetSeed(ClientConfig.Seed);
                var pre = new List<CL_GameManager.SessionFlag>();
                foreach (var f in ClientConfig.PresessionFlags) pre.Add(new CL_GameManager.SessionFlag { name = f.name, state = f.state, data = f.data });
                CL_GameManager.presessionFlags = pre;
                LevelChain.InitialGenDone = false;
                ClientStarted = false;
            }
        }

        internal static void InitializeGlobalsPostfix()
        {
            var cfg = _capturing ?? new SessionConfig();
            _capturing = null;
            cfg.CaptureAfterInit();
            _lastConfig = cfg;
            if (!Net.Active) return;
            if (IsMenuGamemode()) return; // the main menu is itself a gamemode scene (GM_MainMenu): not a run
            WorldLoader.customSeed = true;
            if (Net.IsHost) { HostBeginRun(cfg); return; }
            if (ClientFollowing && ClientConfig != null)
            {
                CL_GameManager.currentDifficulty = ClientConfig.Difficulty;
                CL_GameManager.runRoaches = ClientConfig.RunRoaches;
                if (WorldLoader.instance != null && WorldLoader.instance.seed != ClientConfig.Seed)
                    CtLog.Warn($"[World] run seed {WorldLoader.instance.seed} differs from host {ClientConfig.Seed}");
                StartGate.Arm();
                if (_clientReleaseReceived) StartGate.Release("host released before this client loaded");
            }
        }
    }

    // ====================================================================== start gate

    /// <summary>
    /// Start freeze. CL_GameManager.LoadIn already freezes the game (SetTimescale(0), loading screen) until
    /// WorldLoader.isLoaded; in a session the freeze is extended until every following peer reported its world loaded
    /// (host, 30 s timeout) or the host released it (client). Implemented by wrapping the LoadIn coroutine (it waits
    /// before the step that would observe isLoaded and fade in) and by RefreshTimescale returning 0 while holding.
    /// A join-in-progress client only holds itself until its join sync completed; the host never waits for joiners.
    /// </summary>
    public static class StartGate
    {
        private static bool _armed, _released;
        private static float _armedAt;

        public static bool Holding => Net.Active && _armed && !_released;
        public static bool Released => _released;
        public static float Elapsed => _armed ? Time.realtimeSinceStartup - _armedAt : 0f;

        internal static void Arm() { _armed = true; _released = false; _armedAt = Time.realtimeSinceStartup; }
        internal static void Reset() { _armed = false; _released = false; }

        internal static void Release(string why)
        {
            if (!_armed || _released) return;
            _released = true;
            CtLog.Info($"[World] start gate released ({why}) after {Elapsed:F1}s");
        }

        internal static IEnumerator Wrap(IEnumerator inner)
        {
            if (inner == null) yield break;
            while (true)
            {
                while (Holding && WorldLoader.isLoaded) yield return null;
                bool more;
                try { more = inner.MoveNext(); }
                catch (Exception e) { CtLog.Error("[World] LoadIn", e); yield break; }
                if (!more) yield break;
                yield return inner.Current;
            }
        }
    }

    // ====================================================================== patches

    [CriticalPatch]
    [HarmonyPatch(typeof(CL_GameManager), "InitializeGlobals")]
    internal static class Patch_CL_GameManager_InitializeGlobals
    {
        private static void Prefix(CL_GameManager __instance) => RunLifecycle.InitializeGlobalsPrefix(__instance);
        private static void Postfix() => RunLifecycle.InitializeGlobalsPostfix();
    }

    [HarmonyPatch(typeof(WorldLoader), "Awake")]
    internal static class Patch_WorldLoader_Awake
    {
        // A new WorldLoader means a new world: drop records of the previous scene (pending host chunks are kept).
        private static void Prefix() => LevelChain.ClearAll();
    }

    /// <summary>Client Start: run under Net.Suppress (it mirrors the host's start-of-run flags); then drop profile flags.</summary>
    [HarmonyPatch(typeof(CL_GameManager), "Start")]
    internal static class Patch_CL_GameManager_Start
    {
        private static void Prefix(out bool __state)
        {
            __state = Net.IsClient;
            if (__state) Net.Suppress();
        }

        private static void Postfix()
        {
            if (!Net.IsClient) return;
            FlagSync.ClientAfterStart();
            RunLifecycle.ClientStarted = true;
        }

        private static void Finalizer(bool __state)
        {
            if (__state) new Net.SuppressScope().Dispose();
        }
    }

    [HarmonyPatch(typeof(CL_GameManager), "LoadIn")]
    internal static class Patch_CL_GameManager_LoadIn
    {
        private static void Postfix(ref IEnumerator __result)
        {
            if (Net.Active) __result = StartGate.Wrap(__result);
        }
    }

    /// <summary>Clients cannot restart (Ctrl+;, console restart, end screen restart, ChangeState("restart")).</summary>
    [CriticalPatch]
    [HarmonyPatch(typeof(CL_GameManager), nameof(CL_GameManager.RestartScene))]
    internal static class Patch_CL_GameManager_RestartScene
    {
        private static bool Prefix()
        {
            if (!Net.IsClient) return true;
            CtLog.Info("[World] restart is host-only in a session (waiting for the host)");
            return false;
        }
    }

    /// <summary>Clients may only load the main menu by themselves (leaving the run); runs come from the host.</summary>
    [HarmonyPatch(typeof(CL_GameManager), nameof(CL_GameManager.LoadScene), new[] { typeof(string), typeof(bool) })]
    internal static class Patch_CL_GameManager_LoadScene
    {
        private static bool Prefix(string l)
        {
            if (!Net.IsClient || l == RunLifecycle.MenuScene) return true;
            CtLog.Info($"[World] client scene load '{l}' blocked (the host drives runs)");
            return false;
        }
    }

    /// <summary>Win is host-authoritative: a client asks, the host wins and broadcasts.</summary>
    [HarmonyPatch(typeof(CL_GameManager), nameof(CL_GameManager.Win))]
    internal static class Patch_CL_GameManager_Win
    {
        private static bool Prefix()
        {
            if (!Net.IsClient || Net.Suppressed) return true;
            Net.Send(new WinRequestMsg { RunId = RunLifecycle.ClientConfig?.RunId ?? 0 }, Target.Host);
            return false;
        }

        private static void Postfix()
        {
            if (Net.IsHost && !Net.Suppressed && RunLifecycle.HostRunActive)
                Net.Send(new RunWinMsg { RunId = RunLifecycle.RunId }, Target.Others);
        }
    }
}
