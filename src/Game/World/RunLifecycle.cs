using System;
using System.Collections;
using System.Collections.Generic;
using ClimbTogether.Game.Players;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ClimbTogether.Game.World
{
    public static class RunLifecycle
    {

        public static bool HostRunActive { get; private set; }
        public static uint RunId { get; private set; }
        public static SessionConfig HostConfig { get; private set; }
        internal static bool SeedPicked;
        internal static readonly HashSet<byte> Followers = new HashSet<byte>();
        internal static readonly HashSet<byte> Ready = new HashSet<byte>();
        private static SessionConfig _capturing;
        private static bool _hostSelfInGame;

        public static SessionConfig ClientConfig { get; private set; }
        public static uint FollowedRunId => ClientConfig?.RunId ?? 0;
        public static uint CurrentRunId => Net.IsHost ? RunId : FollowedRunId;
        public static bool ClientFollowing { get; private set; }
        public static bool ClientWorldBuilt { get; private set; }
        public static bool ClientStarted { get; internal set; }
        private static bool _clientAlreadyRunning;
        internal static bool JoinedStartedRun => Net.IsClient && (_clientAlreadyRunning || ClientConfig?.Continued == true);
        private static int _clientRevives;
        private static float _clientBuiltAt;
        private static bool _menuByHost;
        private static float _strayRunSince = -1f;
        private static float _noStrayUntil;
        private static bool _clientReleaseReceived;
        internal static event Action ClientRunChanged;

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


        internal static void HostBeginRun(SessionConfig cfg)
        {
            RunId++;
            cfg.RunId = RunId;
            cfg.Continued = CoopSaves.ContinueLoading;
            HostConfig = cfg;
            HostRunActive = true;
            _hostSelfInGame = false;
            Followers.Clear();
            Ready.Clear();
            SetStatus(Net.LocalPeer, true, false);
            SessionPause.HostRunStarted();
            int n = 0;
            foreach (var p in Net.Peers) if (!p.IsLocal) n++;
            if (n > 0) StartGate.Arm(); else StartGate.Reset();
            foreach (var p in Net.Peers) if (!p.IsLocal) SendRunStart(p.Id);
            CtLog.Info($"[World] host run started: {cfg} ({n} clients following)");
        }

        internal static void SendRunStart(byte peer)
        {
            if (!Net.IsHost || HostConfig == null) return;
            WorldModule.HostPublishNow();
            var wl = WorldLoader.instance;
            if (wl != null) HostConfig.Seed = wl.seed;
            var top = LevelChain.HostTopBranch(wl);
            var initial = LevelChain.HostSnapshot(top);
            bool built = initial.Entries.Count > 0;
            var msg = new RunStartMsg
            {
                Config = HostConfig,
                Revives = CoopSaves.ContinueLoading ? CoopSaves.StagedRevives() : TeamRevive.ReviveCount,
                AlreadyRunning = !StartGate.Holding,
                Initial = built ? initial : null,
                PartialRoot = built && top.parentLevel != null,
                HostBranch = built && wl.currentBranch != top ? wl.currentBranch.id : "",
                Branches = built ? LevelChain.HostSideBranches(wl, top) : null,
            };
            Net.Send(msg, Target.ToPeer(peer));
            Followers.Add(peer);
            Ready.Remove(peer);
            Replicator.ForgetSynced(peer);
            SetStatus(peer, true, false);
            CtLog.Info($"[World] RunStart -> peer {peer} (run {RunId}, {(msg.Initial?.Entries.Count ?? 0)} levels, {(msg.Branches?.Count ?? 0)} side branches, running={msg.AlreadyRunning})");
        }

        private static void OnWorldReady(WorldReadyMsg m, MessageContext ctx)
        {
            if (!Net.IsHost || !HostRunActive || m.RunId != RunId || !Followers.Contains(ctx.Sender)) return;
            if (!Ready.Add(ctx.Sender)) return;
            SetStatus(ctx.Sender, true, true);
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
            if (!Net.IsHost || (m.RunId != 0 && m.RunId != RunId)) return;
            Followers.Remove(ctx.Sender);
            Ready.Remove(ctx.Sender);
            CtLog.Info($"[World] peer {ctx.Sender} left the run and stays in the session");
            SetStatus(ctx.Sender, false, false);
        }

        private static void OnWinRequest(WinRequestMsg m, MessageContext ctx)
        {
            if (!Net.IsHost || !HostRunActive || m.RunId != RunId || !Ready.Contains(ctx.Sender)) return;
            var gm = CL_GameManager.gMan;
            if (gm == null || CL_GameManager.runHasEnded) return;
            CtLog.Info($"[World] peer {ctx.Sender} reached the win condition");
            gm.Win();
        }

        internal static void HostUpdate()
        {
            if (!Net.IsHost) return;
            if (HostRunActive && !_hostSelfInGame && LocalWorldReady)
            {
                _hostSelfInGame = true;
                SetStatus(Net.LocalPeer, true, true);
            }
            if (StartGate.Holding)
            {
                bool all = LocalWorldReady;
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
            if (!Net.IsHost || scene != NetScene.Menu || !HostRunActive) return;
            HostRunActive = false;
            Net.Send(new ReturnToMenuMsg { RunId = RunId }, Target.Others);
            foreach (var p in Followers) { SetStatus(p, false, false); Replicator.ForgetSynced(p); }
            Followers.Clear(); Ready.Clear();
            SetStatus(Net.LocalPeer, false, false);
            StartGate.Reset();
            CtLog.Info("[World] host returned to the menu");
        }

        internal static void HostSessionStarted()
        {
            if (CL_GameManager.gMan == null || (WorldLoader.instance == null && !SceneWorld.Applies) || IsMenuGamemode()) return;
            var gm = CL_GameManager.gMan;
            if (WorldPause.MenuOpen) gm.UnPause();
            CtLog.Info("[World] hosting started during a run: restarting it");
            gm.RestartScene();
        }

        internal static void PeerJoined(NetPeerInfo p)
        {
            if (!Net.IsHost || p.IsLocal) return;
            foreach (var other in Net.Peers)
                if (other.Id != p.Id && (other.InRun || other.InGame)) Net.Send(Status(other), Target.ToPeer(p.Id));
            if (HostRunActive) SendRunStart(p.Id);
        }

        internal static void PeerLeft(NetPeerInfo p)
        {
            Followers.Remove(p.Id);
            Ready.Remove(p.Id);
        }

        private static PeerStatusMsg Status(NetPeerInfo p) => new PeerStatusMsg { Peer = p.Id, InRun = p.InRun, InGame = p.InGame };

        private static void SetStatus(byte peer, bool inRun, bool inGame)
        {
            var info = Net.GetPeer(peer);
            if (!Net.IsHost || info == null) return;
            bool left = info.InRun && !inRun && HostRunActive;
            ApplyStatus(info, inRun, inGame);
            Net.Send(Status(info), Target.Others);
            if (left) Net.RaisePeerLeftRun(info);
        }

        private static void OnPeerStatus(PeerStatusMsg m, MessageContext ctx)
        {
            if (!ctx.FromHost || Net.IsHost) return;
            var info = Net.GetPeer(m.Peer);
            if (info == null) return;
            bool left = info.InRun && !m.InRun && ClientFollowing && !info.IsLocal;
            ApplyStatus(info, m.InRun, m.InGame);
            if (left) Net.RaisePeerLeftRun(info);
        }

        private static void ApplyStatus(NetPeerInfo info, bool inRun, bool inGame)
        {
            bool joined = inRun && !info.InRun;
            info.InRun = inRun;
            info.InGame = inGame;
            if (joined && !info.IsLocal) RemotePlayers.GetOrAdd(info.Id);
            PlayerRegistry.RefreshRun();
        }


        internal static bool IsMenuGamemode()
        {
            var gm = CL_GameManager.gamemode;
            if (gm != null && (gm.name == NetScene.MenuGamemode || gm.gamemodeScene == NetScene.Menu)) return true;
            return NetScene.InMenu && (gm == null || gm.gamemodeScene == NetScene.Menu);
        }

        private static RunStartMsg? _deferredRunStart;
        private static float _deferredSince;

        internal static void RetryDeferredRunStart()
        {
            if (_deferredRunStart == null || !Net.IsClient) { _deferredRunStart = null; return; }
            if (!GameAssets.Ready) { if (Time.realtimeSinceStartup - _deferredSince > 120f) { CtLog.Error("[World] gave up waiting for game assets to follow the host run"); Net.Send(new ClientLeftRunMsg { RunId = _deferredRunStart.Value.Config.RunId }, Target.Host); _deferredRunStart = null; } return; }
            var m = _deferredRunStart.Value; _deferredRunStart = null;
            OnRunStart(m, new MessageContext(NetConst.HostPeer, Net.Time, Delivery.Reliable));
        }


        private static void OnRunStart(RunStartMsg m, MessageContext ctx)
        {
            if (!Net.IsClient || !ctx.FromHost || m.Config == null) return;
            if (!GameAssets.Ready) { _deferredRunStart = m; _deferredSince = Time.realtimeSinceStartup; CtLog.Info("[World] host run start received during boot; will follow once game assets are loaded"); return; }
            var cfg = m.Config;
            var gm = CL_AssetManager.GetGamemodeAsset(cfg.GamemodeAsset);
            if (gm == null) gm = CL_AssetManager.GetGamemodeAsset(cfg.GamemodeName);
            if (gm == null)
            {
                CtLog.Error($"[World] host gamemode '{cfg.GamemodeName}' ({cfg.GamemodeAsset}) is not available here (content mismatch)");
                Net.Send(new ClientLeftRunMsg { RunId = cfg.RunId }, Target.Host);
                return;
            }
            JoinSync.ResetRun();
            bool runChanged = ClientConfig == null || ClientConfig.RunId != cfg.RunId;
            ClientConfig = cfg;
            if (runChanged) { try { ClientRunChanged?.Invoke(); } catch (Exception e) { CtLog.Error("[World] run change handler", e); } }
            ClientFollowing = true;
            CtLog.Info($"[World] following host progression: {cfg.Progression.Count} unlocks, {cfg.FacilityUpgrades.Count} facility upgrades, {cfg.StatUnlocks.Count} stat item unlocks, xp {cfg.Experience}");
            HostProgression.Recheck();
            ClientWorldBuilt = false;
            ClientStarted = false;
            _clientAlreadyRunning = m.AlreadyRunning;
            _clientRevives = m.Revives;
            _menuByHost = false;
            _strayRunSince = -1f;
            _clientReleaseReceived = false;
            LevelChain.Pending.Clear();
            LevelChain.HoldForNewWorld = true;
            LevelChain.SetInitialBranches(m.Branches, m.HostBranch, m.PartialRoot);
            if (m.Initial != null && m.Initial.Entries.Count > 0) LevelChain.Pending.Add((m.Initial, Time.realtimeSinceStartup));
            foreach (var (run, chunk) in WorldModule.EarlyChunks)
                if (run == cfg.RunId && chunk.Entries.Count > 0) LevelChain.Pending.Add((chunk, Time.realtimeSinceStartup));
            WorldModule.EarlyChunks.Clear();
            FlagSync.ResetClient();
            StartGate.Reset();

            CL_GameManager.gamemode = gm;
            var args = WorldAccess.GamemodeArgs;
            if (args != null) { args.Clear(); args.AddRange(cfg.Args); }
            WorldAccess.SetPresetSeed(cfg.Seed);
            CL_SaveManager.loadSessionSaveOnLoad = false;
            CL_SaveManager.isSavedRun = false;
            CtLog.Info($"[World] following host run: {cfg}; loading scene {gm.gamemodeScene} ({(m.Initial?.Entries.Count ?? 0)} levels already built, running={m.AlreadyRunning})");
            SceneManager.LoadScene(gm.gamemodeScene);
        }

        internal static bool LocalWorldReady => SceneWorld.Applies ? SceneWorld.Indexed : WorldLoader.instance != null && WorldLoader.isLoaded;

        internal static void OnClientSceneWorldIndexed()
        {
            if (ClientFollowing && !ClientWorldBuilt) OnClientWorldBuilt();
        }

        internal static void OnClientWorldBuilt()
        {
            ClientWorldBuilt = true;
            _clientBuiltAt = Time.realtimeSinceStartup;
            var me = Net.GetPeer(Net.LocalPeer);
            if (me != null) me.InGame = true;
            Net.Send(new WorldReadyMsg { RunId = FollowedRunId }, Target.Host);
            CtLog.Info("[World] world built from the host chain; reported ready");
        }

        private static void OnStartRelease(StartReleaseMsg m, MessageContext ctx)
        {
            if (!ctx.FromHost || ClientConfig == null || m.RunId != ClientConfig.RunId) return;
            _clientReleaseReceived = true;
            StartGate.Release("host released the start");
        }

        private static void OnReturnToMenu(ReturnToMenuMsg m, MessageContext ctx)
        {
            if (!ctx.FromHost) return;
            _menuByHost = true;
            _noStrayUntil = Time.realtimeSinceStartup + 10f;
            JoinSync.ResetRun();
            FlagSync.ResetClient();
            ClientFollowing = false;
            ClientConfig = null;
            ClientWorldBuilt = false;
            ClientStarted = false;
            StartGate.Reset();
            LevelChain.Pending.Clear();
            WorldModule.EarlyChunks.Clear();
            if (!NetScene.InMenu)
            {
                CtLog.Info("[World] host returned to the menu; following");
                CL_GameManager.gamemode = null;
                SceneManager.LoadScene(NetScene.Menu);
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
            uint run = FollowedRunId;
            _noStrayUntil = Time.realtimeSinceStartup + 10f;
            JoinSync.ResetRun();
            FlagSync.ResetClient();
            ClientFollowing = false;
            ClientConfig = null;
            ClientWorldBuilt = false;
            ClientStarted = false;
            StartGate.Reset();
            LevelChain.Pending.Clear();
            WorldModule.EarlyChunks.Clear();
            if (Net.IsClient) Net.Send(new ClientLeftRunMsg { RunId = run }, Target.Host);
            if (!NetScene.InMenu)
            {
                CL_GameManager.gamemode = null;
                SceneManager.LoadScene(NetScene.Menu);
            }
        }

        internal static void ClientSceneLoaded(string scene)
        {
            if (!Net.IsClient) return;
            if (scene == NetScene.Menu)
            {
                if (ClientFollowing && !_menuByHost)
                {
                    Net.Send(new ClientLeftRunMsg { RunId = FollowedRunId }, Target.Host);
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
            if (!ClientFollowing && CL_GameManager.gMan != null && Time.realtimeSinceStartup > _noStrayUntil && !NetScene.InMenu)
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
            if (StartGate.Holding && _clientAlreadyRunning && ClientWorldBuilt && Time.realtimeSinceStartup - _clientBuiltAt > 15f)
                StartGate.Release("join sync timeout");
            if (StartGate.Holding && StartGate.Elapsed > 120f) StartGate.Release("start timeout");
        }

        internal static void SessionEnded()
        {
            bool wasFollowing = ClientFollowing;
            if (wasFollowing && !NetScene.InMenu) Economy.RoachIncome.LeavingRun(ClientConfig);
            HostRunActive = false;
            Followers.Clear(); Ready.Clear();
            ClientFollowing = false;
            ClientConfig = null;
            ClientWorldBuilt = false;
            ClientStarted = false;
            StartGate.Reset();
            LevelChain.Pending.Clear();
            WorldModule.EarlyChunks.Clear();
            FlagSync.ResetClient();
            _deferredRunStart = null;
            WorldAccess.SetPresetSeed(0);
            if (NetScene.InMenu) WorldLoader.customSeed = false;
            if (wasFollowing && !NetScene.InMenu)
            {
                CtLog.Info("[World] session ended: returning to the menu");
                CL_GameManager.gamemode = null;
                SceneManager.LoadScene(NetScene.Menu);
            }
        }


        internal static void InitializeGlobalsPrefix(CL_GameManager gm)
        {
            _capturing = SessionConfig.CaptureBeforeInit(gm);
            if (!Net.Active) return;
            if (!(Net.IsHost && CoopSaves.ContinueLoading))
            {
                CL_SaveManager.loadSessionSaveOnLoad = false;
                CL_SaveManager.isSavedRun = false;
            }
            if (Net.IsClient && ClientFollowing && ClientConfig != null)
            {
                var gmAsset = CL_AssetManager.GetGamemodeAsset(ClientConfig.GamemodeAsset);
                if (gmAsset != null) CL_GameManager.gamemode = gmAsset;
                var args = WorldAccess.GamemodeArgs;
                if (args != null) { args.Clear(); args.AddRange(ClientConfig.Args); }
                WorldAccess.SetPresetSeed(ClientConfig.Seed);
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
            if (!Net.Active) return;
            if (IsMenuGamemode()) return;
            WorldLoader.customSeed = true;
            if (Net.IsHost) { HostBeginRun(cfg); return; }
            if (ClientFollowing && ClientConfig != null)
            {
                CL_GameManager.currentDifficulty = ClientConfig.Difficulty;
                CL_GameManager.runRoaches = ClientConfig.RunRoaches;
                TeamRevive.ReviveCount = _clientRevives;
                if (WorldLoader.instance != null && WorldLoader.instance.seed != ClientConfig.Seed)
                    CtLog.Warn($"[World] run seed {WorldLoader.instance.seed} differs from host {ClientConfig.Seed}");
                StartGate.Arm();
                if (_clientReleaseReceived) StartGate.Release("host released before this client loaded");
            }
        }
    }


    public static class StartGate
    {
        private static bool _armed, _released;
        internal static bool LoadingIn { get; private set; }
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
                bool more, joined = RunLifecycle.JoinedStartedRun;
                LoadingIn = true;
                if (joined) CL_SaveManager.isSavedRun = true;
                try { more = inner.MoveNext(); }
                catch (Exception e) { CtLog.Error("[World] LoadIn", e); yield break; }
                finally { LoadingIn = false; if (joined) CL_SaveManager.isSavedRun = false; }
                if (!more) yield break;
                yield return inner.Current;
            }
        }
    }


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
        private static void Prefix() => LevelChain.ClearAll();
    }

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

    [HarmonyPatch(typeof(CL_GameManager), nameof(CL_GameManager.LoadScene), new[] { typeof(string), typeof(bool) })]
    internal static class Patch_CL_GameManager_LoadScene
    {
        private static bool Prefix(string l)
        {
            if (!Net.IsClient || l == NetScene.Menu) return true;
            CtLog.Info($"[World] client scene load '{l}' blocked (the host drives runs)");
            return false;
        }
    }

    [HarmonyPatch(typeof(CL_GameManager), nameof(CL_GameManager.Win))]
    internal static class Patch_CL_GameManager_Win
    {
        private static bool Prefix()
        {
            if (!Net.IsClient || Net.Suppressed) return true;
            Net.Send(new WinRequestMsg { RunId = RunLifecycle.FollowedRunId }, Target.Host);
            return false;
        }

        private static void Postfix()
        {
            if (Net.IsHost && !Net.Suppressed && RunLifecycle.HostRunActive)
                Net.Send(new RunWinMsg { RunId = RunLifecycle.RunId }, Target.Others);
        }
    }
}
