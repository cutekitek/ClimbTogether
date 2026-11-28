using System;
using BepInEx.Configuration;

namespace ClimbTogether
{
    public enum TransportKind { Steam, Local }

    /// <summary>How a dead player comes back (both respawn at the next breakroom above the death point).</summary>
    public enum RespawnMode
    {
        /// <summary>Option ("instant"): respawn at the next breakroom above the death point as soon as it is generated.</summary>
        NextBreakroom,
        /// <summary>Default: spectate until a living teammate reaches that breakroom (at least 5 s), then respawn there.</summary>
        WhenTeammateReachesBreakroom,
    }

    /// <summary>Fixed co-op rules for this mod (decided by the design, not user-configurable).</summary>
    public static class GameRules
    {
        /// <summary>Players including the host.</summary>
        public const int MaxPlayers = Networking.NetConst.MaxPlayers; // 4
        /// <summary>A dead player respawns at the next breakroom (safe area) above the death point, once a living teammate reached it.</summary>
        public const bool RespawnAtNextBreakroom = true;
        /// <summary>The run ends (game over for everyone) only when all players are dead at the same time.</summary>
        public const bool GameOverWhenAllDead = true;
        /// <summary>The death mass (DEN_DeathFloor) follows the lowest living player (the nearest one in the Abyss).</summary>
        public const bool MassChasesLowestPlayer = true;
        /// <summary>No tether: players may be any distance apart.</summary>
        public const bool FreeRoaming = true;
    }

    /// <summary>BepInEx config + command-line overrides.</summary>
    public static class CtConfig
    {
        public static ConfigEntry<string> PlayerName;
        public static ConfigEntry<TransportKind> Transport;
        public static ConfigEntry<string> LocalAddress;
        public static ConfigEntry<int> LocalPort;
        public static ConfigEntry<int> SimLatencyMs;
        public static ConfigEntry<int> SimJitterMs;
        public static ConfigEntry<float> SimLossPercent;
        public static ConfigEntry<bool> Verbose;
        public static ConfigEntry<bool> ShowNetOverlay;
        public static ConfigEntry<UnityEngine.KeyCode> MenuKey;
        /// <summary>Host setting (the host decides respawns).</summary>
        public static ConfigEntry<RespawnMode> Respawn;

        /// <summary>From command line: "-ct-host" / "-ct-join [addr]" auto-start a session (dev/testing).</summary>
        public static string AutoStart; // null | "host" | "join"
        public static string AutoJoinAddress;
        /// <summary>"-ct-nosteam": run without Steam networking (second local instance).</summary>
        public static bool NoSteam;

        // Command-line overrides never write back into the config file.
        private static TransportKind? _transportOverride;
        private static int? _portOverride;
        private static string _nameOverride;
        public static TransportKind EffectiveTransport => _transportOverride ?? Transport.Value;
        public static int EffectivePort => _portOverride ?? LocalPort.Value;
        public static string EffectiveName => _nameOverride ?? PlayerName.Value;
        public static RespawnMode? RespawnOverride;
        // Network simulation overrides (testing): -ct-sim-latency MS, -ct-sim-jitter MS, -ct-sim-loss PERCENT
        private static int? _simLatency, _simJitter; private static float? _simLoss;
        public static int EffectiveSimLatencyMs => _simLatency ?? SimLatencyMs.Value;
        public static int EffectiveSimJitterMs => _simJitter ?? SimJitterMs.Value;
        public static float EffectiveSimLossPercent => _simLoss ?? SimLossPercent.Value;
        public static RespawnMode EffectiveRespawn => RespawnOverride ?? (Respawn != null ? Respawn.Value : RespawnMode.WhenTeammateReachesBreakroom);

        public static void Bind(ConfigFile cfg)
        {
            PlayerName = cfg.Bind("General", "PlayerName", "", "Name shown to other players. Empty = Steam persona name.");
            Transport = cfg.Bind("Network", "Transport", TransportKind.Steam, "Steam = Steam lobbies + relay sockets (release). Local = direct TCP/UDP (LAN, testing).");
            LocalAddress = cfg.Bind("Network", "LocalAddress", "127.0.0.1", "Host address used by the Local transport when joining.");
            LocalPort = cfg.Bind("Network", "LocalPort", 27777, "Port used by the Local transport.");
            SimLatencyMs = cfg.Bind("Debug", "SimLatencyMs", 0, "Local transport: added one-way latency (ms).");
            SimJitterMs = cfg.Bind("Debug", "SimJitterMs", 0, "Local transport: random jitter (ms).");
            SimLossPercent = cfg.Bind("Debug", "SimLossPercent", 0f, "Local transport: unreliable packet loss (%).");
            Verbose = cfg.Bind("Debug", "VerboseLogging", false, "Log debug output.");
            ShowNetOverlay = cfg.Bind("Debug", "ShowNetOverlay", false, "Show the network stats overlay (toggle in game with F8).");
            MenuKey = cfg.Bind("General", "MenuKey", UnityEngine.KeyCode.F7, "Opens the ClimbTogether multiplayer menu.");
            // new key (0.3.4 wrote "RespawnMode = NextBreakroom" into every config file, which would pin the old default)
            Respawn = cfg.Bind("Rules", "RespawnRule", RespawnMode.WhenTeammateReachesBreakroom,
                "Host only. WhenTeammateReachesBreakroom (default): a dead player spectates until a living teammate reaches the next breakroom " +
                "above where they died (at least 5 s), then respawns there. NextBreakroom: instant, they respawn there as soon as it exists. " +
                "In both modes the run ends when all players are dead.");

            var args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i].ToLowerInvariant();
                string next = i + 1 < args.Length && !args[i + 1].StartsWith("-") ? args[i + 1] : null;
                switch (a)
                {
                    case "-ct-host": AutoStart = "host"; break;
                    case "-ct-join": AutoStart = "join"; AutoJoinAddress = next; break;
                    case "-ct-local": _transportOverride = TransportKind.Local; break;
                    case "-ct-nosteam": NoSteam = true; _transportOverride = TransportKind.Local; break;
                    case "-ct-port": if (int.TryParse(next, out int p)) _portOverride = p; break;
                    case "-ct-name": if (next != null) _nameOverride = next; break;
                    case "-ct-verbose": CtLog.Verbose = true; break;
                    case "-ct-sim-latency": if (int.TryParse(next, out int sl)) _simLatency = sl; break;
                    case "-ct-sim-jitter": if (int.TryParse(next, out int sj)) _simJitter = sj; break;
                    case "-ct-sim-loss": if (float.TryParse(next, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float slo)) _simLoss = slo; break;
                    case "-ct-respawn-team": RespawnOverride = RespawnMode.WhenTeammateReachesBreakroom; break;
                    case "-ct-respawn-next":
                    case "-ct-respawn-instant": RespawnOverride = RespawnMode.NextBreakroom; break;
                }
            }
            CtLog.Verbose |= Verbose.Value;
        }
    }
}
