using System;
using ClimbTogether.Networking.Session;
using ClimbTogether.Networking.Transport;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Networking.SessionUnity
{
    /// <summary>
    /// Unity glue for the session layer: owns the <see cref="NetSession"/>, installs it as <see cref="Net.Backend"/>
    /// and <see cref="SessionControl.Impl"/>, picks the transport from config, polls it every frame (Update) and
    /// flushes outgoing packets after all modules ran (LateUpdate), handles -ct-host / -ct-join / +connect_lobby
    /// and Steam invites, and leaves cleanly when the game quits.
    /// </summary>
    public sealed class SessionModule : CtModule
    {
        public override string Name => "Session";
        public override int Order => -100;

        public static SessionModule Instance { get; private set; }
        public static NetSession Session { get; private set; }

        private bool _steamHooked, _autoDone, _prevRunInBackground;
        private string _pendingJoin; // from +connect_lobby or a Steam invite while Steam was not ready
        private float _autoDeadline = -1f;

        private static bool SteamMode => CtConfig.EffectiveTransport == TransportKind.Steam && !CtConfig.NoSteam;

        /// <summary>Steam persona name, or null when Steam is unavailable / disabled.</summary>
        public static string PersonaName => SteamMode ? SteamGlue.PersonaName() : null;

        public override void Init()
        {
            Instance = this;
            var opt = new SessionOptions
            {
                TransportFactory = CreateTransport,
                TransportName = SteamMode ? "Steam" : "Local",
                LocalName = ResolveName,
                LocalSteamId = () => SteamMode ? SteamGlue.SteamId() : 0UL,
                GameMvid = BuildInfo.GameMvid,
                ModVersion = BuildInfo.ModVersion,
                CanStart = CanStart,
                DefaultJoinAddress = () => SteamMode ? null : CtConfig.LocalAddress.Value + ":" + CtConfig.EffectivePort,
            };
            Session = new NetSession(opt);
            Net.Backend = Session;
            SessionControl.Impl = Session;
            Application.quitting += OnQuit;
            Net.SessionStarted += OnStarted;
            Net.SessionEnded += OnEnded;

            var args = Environment.GetCommandLineArgs();
            for (int i = 0; i + 1 < args.Length; i++)
                if (args[i].Equals("+connect_lobby", StringComparison.OrdinalIgnoreCase)) _pendingJoin = args[i + 1];
            if (CtConfig.AutoStart != null) _autoDeadline = 2f; // give the game a moment to settle (and Steam to init)
            CtLog.Info($"Session: transport {opt.TransportName}, name '{ResolveName()}'");
        }

        private static string ResolveName()
        {
            string n = CtConfig.EffectiveName;
            if (!string.IsNullOrWhiteSpace(n)) return n;
            n = PersonaName;
            return string.IsNullOrWhiteSpace(n) ? "Player" : n;
        }

        private static string CanStart()
        {
            if (!PatchVerifier.MultiplayerSafe)
                return "Multiplayer is disabled: critical patches failed for this game version (see the BepInEx log).";
            if (SteamMode && !SteamGlue.Valid())
                return "Steam is not available. Start the game through Steam, or set Network.Transport = Local.";
            return null;
        }

        private static ITransport CreateTransport()
        {
            if (SteamMode) return SteamGlue.CreateTransport(BuildInfo.ModVersion);
            var sim = new NetworkSimulation
            {
                LatencyMs = CtConfig.EffectiveSimLatencyMs,
                JitterMs = CtConfig.EffectiveSimJitterMs,
                LossPercent = CtConfig.EffectiveSimLossPercent,
            };
            return new LocalTransport(CtConfig.EffectivePort, sim.Enabled ? sim : null);
        }

        public override void Update()
        {
            if (SteamMode && !_steamHooked && SteamGlue.Valid())
            {
                _steamHooked = true;
                SteamGlue.Hook(OnSteamJoinRequested);
            }

            if (_pendingJoin != null && Session.State == SessionState.Offline && (!SteamMode || _steamHooked))
            {
                string a = _pendingJoin;
                _pendingJoin = null;
                Session.Join(a);
            }
            else if (!_autoDone && _autoDeadline >= 0f && Time.realtimeSinceStartup >= _autoDeadline)
            {
                if (!SteamMode || _steamHooked || Time.realtimeSinceStartup > _autoDeadline + 15f)
                {
                    _autoDone = true;
                    if (CtConfig.AutoStart == "host") Session.Host();
                    else if (CtConfig.AutoStart == "join") Session.Join(CtConfig.AutoJoinAddress);
                }
            }

            Session.Update();
            if (SteamMode && Session.Active) SteamGlue.SetGroupSize(Session.Peers.Count);
        }

        public override void LateUpdate() => Session.Flush();

        private void OnSteamJoinRequested(string address)
        {
            if (Session.State != SessionState.Offline) Session.Leave();
            _pendingJoin = address;
        }

        private void OnStarted()
        {
            // A host that alt-tabs must keep simulating and pumping the network.
            _prevRunInBackground = Application.runInBackground;
            Application.runInBackground = true;
        }

        private void OnEnded(string reason) => Application.runInBackground = _prevRunInBackground;

        private void OnQuit()
        {
            try { Session?.Leave(); } catch (Exception e) { CtLog.Warn("Leave on quit: " + e.Message); }
        }

        /// <summary>Called before the game shuts Steam down: close sockets and leave the lobby first.</summary>
        internal static void OnSteamShutdown()
        {
            if (SteamMode && Session != null && Session.State != SessionState.Offline) Session.Leave();
        }
    }

    /// <summary>
    /// All Facepunch calls live here so that the Local transport / -ct-nosteam path never JIT-compiles a method
    /// that references Steamworks types.
    /// </summary>
    internal static class SteamGlue
    {
        public static bool Valid()
        {
            try { return Steamworks.SteamClient.IsValid; } catch { return false; }
        }

        public static string PersonaName()
        {
            try { return Steamworks.SteamClient.IsValid ? Steamworks.SteamClient.Name : null; } catch { return null; }
        }

        public static ulong SteamId()
        {
            try { return Steamworks.SteamClient.IsValid ? Steamworks.SteamClient.SteamId.Value : 0UL; } catch { return 0UL; }
        }

        public static ITransport CreateTransport(string modVersion) => new SteamTransport(modVersion);

        public static void Hook(Action<string> onJoin)
        {
            try
            {
                Steamworks.SteamNetworkingUtils.InitRelayNetworkAccess();
                SteamTransport.HookJoinRequests();
                SteamTransport.JoinRequested += onJoin;
            }
            catch (Exception e) { CtLog.Warn("Steam networking init failed: " + e.Message); }
        }

        public static void SetGroupSize(int n) => SteamPresence.SetGroupSize(n);
    }

    /// <summary>Leave the session (close relay sockets, leave the lobby) before the game shuts Steam down.</summary>
    [HarmonyPatch(typeof(SteamManager), nameof(SteamManager.Shutdown))]
    internal static class SteamShutdownPatch
    {
        private static void Prefix()
        {
            try { SessionModule.OnSteamShutdown(); } catch (Exception e) { CtLog.Warn("Session shutdown: " + e.Message); }
        }
    }
}
