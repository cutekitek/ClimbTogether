using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using BepInEx.Configuration;
using ClimbTogether.Networking;
using HarmonyLib;

namespace ClimbTogether.Game.Events
{
    /// <summary>
    /// Console integration.
    /// <para><b>Routing</b>: every command callback in CommandConsole goes through ExecuteCommand; instead of re-lexing the
    /// line, the callbacks of routed commands are wrapped (lazily, from the ExecuteCommand prefix while Net.Active), so
    /// the game's own lexer, cheat gate (MayUseCommand) and argument handling stay vanilla. A wrapper calls the original
    /// unless this is a client in a session:</para>
    /// <list type="bullet">
    /// <item><see cref="Forward"/> commands (world-affecting) are sent to the host, which executes them only if its config
    ///   allows client cheats and its gamemode allows cheats. They run in the host's context (e.g. spawnentity spawns at
    ///   the host's crosshair).</item>
    /// <item><see cref="HostOnly"/> commands are refused on clients (world generation, scene, time).</item>
    /// <item>Everything else (local player cheats, cosmetics, binds...) stays local.</item>
    /// </list>
    /// The host never executes anything on clients: there is no host→client command message.
    /// </summary>
    public static class EventsConsole
    {
        /// <summary>Toggled by <c>ct_netgraph</c>; read by the UI workstream.</summary>
        public static bool NetGraphRequested;
        public static event Action<bool> NetGraphToggled;

        internal static readonly HashSet<string> Forward = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "spawnentity", "startevent", "punishme",
            "deathgoo-stop", "deathgoo-cankill", "deathgoo-speed", "deathgoo-height", "deathgoo-goaway",
            "teeth-toggleailock",
        };

        internal static readonly HashSet<string> HostOnly = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "load", "loadlevels", "restart", "timescale", "offsetworld", "setgenerationseed",
        };

        internal static ConfigEntry<bool> AllowClientCheats;

        // client view of the host policy
        internal static bool HostAllowsClientCheats;
        internal static bool HostGamemodeAllowsCheats;

        private static bool _executingForRemote;
        private static object _registeredOn;

        // ---------------------------------------------------------------- reflection on CommandConsole internals
        private static readonly FieldInfo F_states = EventsRuntime.Field(typeof(CommandConsole), "states");
        private static readonly Type T_Command = AccessTools.Inner(typeof(CommandConsole), "Command");
        private static readonly Type T_State = AccessTools.Inner(typeof(CommandConsole), "CommandLineState");
        private static readonly FieldInfo F_commands = T_State == null ? null : AccessTools.Field(T_State, "commands");
        private static readonly FieldInfo F_name = T_Command == null ? null : AccessTools.Field(T_Command, "name");
        private static readonly FieldInfo F_callback = T_Command == null ? null : AccessTools.Field(T_Command, "callback");

        private sealed class Wrap { public Action<string[]> Original, Wrapper; }
        private static readonly Dictionary<object, Wrap> _wrapped = new Dictionary<object, Wrap>();

        internal static void Init()
        {
            try
            {
                AllowClientCheats = Plugin.Instance.Config.Bind("Events", "AllowClientCheats", false,
                    "Host: accept world-affecting cheat commands (spawnentity, deathgoo-*, ...) typed by clients. The gamemode must allow cheats too.");
            }
            catch (Exception e) { CtLog.Warn("Events: could not bind config: " + e.Message); }
        }

        internal static bool HostPolicyAllows => (AllowClientCheats?.Value ?? false) && GamemodeAllowsCheats;
        internal static bool GamemodeAllowsCheats => CL_GameManager.gamemode != null && CL_GameManager.gamemode.allowCheats;

        private static IEnumerable<object> AllCommands()
        {
            var inst = CommandConsole.instance;
            if (inst == null || F_states == null || F_commands == null) yield break;
            if (!(F_states.GetValue(inst) is IEnumerable states)) yield break;
            var list = new List<object>();
            foreach (var st in states)
                if (F_commands.GetValue(st) is IDictionary d)
                    foreach (DictionaryEntry e in d) if (e.Value != null) list.Add(e.Value);
            foreach (var c in list) yield return c;
        }

        /// <summary>Wraps the callbacks of routed commands (idempotent; handles commands re-registered later).</summary>
        internal static void EnsureWrapped()
        {
            if (F_name == null || F_callback == null) return;
            foreach (var cmd in AllCommands())
            {
                var name = F_name.GetValue(cmd) as string;
                if (name == null || (!Forward.Contains(name) && !HostOnly.Contains(name))) continue;
                var cb = F_callback.GetValue(cmd) as Action<string[]>;
                if (_wrapped.TryGetValue(cmd, out var w))
                {
                    if (cb == w.Wrapper) continue;
                    // RegisterCommand combined a new callback onto our wrapper: fold it into the original.
                    var extra = cb == null ? null : (Action<string[]>)Delegate.Remove(cb, w.Wrapper);
                    w.Original = (Action<string[]>)Delegate.Combine(w.Original, extra);
                    F_callback.SetValue(cmd, w.Wrapper);
                    continue;
                }
                var wrap = new Wrap { Original = cb };
                string n = name.ToLowerInvariant();
                wrap.Wrapper = args => Dispatch(n, wrap, args);
                _wrapped[cmd] = wrap;
                F_callback.SetValue(cmd, wrap.Wrapper);
            }
        }

        internal static void UnwrapAll()
        {
            if (F_callback == null) { _wrapped.Clear(); return; }
            foreach (var kv in _wrapped)
            {
                var cb = F_callback.GetValue(kv.Key) as Action<string[]>;
                if (cb == kv.Value.Wrapper) F_callback.SetValue(kv.Key, kv.Value.Original);
                else if (cb != null)
                {
                    var extra = (Action<string[]>)Delegate.Remove(cb, kv.Value.Wrapper);
                    F_callback.SetValue(kv.Key, Delegate.Combine(kv.Value.Original, extra));
                }
            }
            _wrapped.Clear();
        }

        private static void Dispatch(string name, Wrap w, string[] args)
        {
            if (!Net.IsClient || _executingForRemote) { w.Original?.Invoke(args); return; }
            if (HostOnly.Contains(name))
            {
                CommandConsole.LogError($"[ClimbTogether] '{name}' can only be used by the host in a multiplayer session.");
                return;
            }
            if (!HostAllowsClientCheats || !HostGamemodeAllowsCheats)
            {
                CommandConsole.LogError($"[ClimbTogether] '{name}' affects the shared world and the host does not allow client cheats.");
                return;
            }
            Net.Send(new EvConsoleForwardMsg { Command = name, Args = args ?? Array.Empty<string>() }, Target.Host);
            CommandConsole.Log($"[ClimbTogether] '{name}' sent to the host.");
        }

        // ---------------------------------------------------------------- host: forwarded commands
        internal static void OnForward(EvConsoleForwardMsg m, MessageContext ctx)
        {
            if (!Net.IsHost || ctx.Sender == NetConst.HostPeer) return;
            string name = (m.Command ?? "").ToLowerInvariant();
            string who = Net.GetPeer(ctx.Sender)?.ToString() ?? ("#" + ctx.Sender);
            if (!Forward.Contains(name)) { Reply(ctx.Sender, $"'{name}' cannot be run on the host.", true); return; }
            if (!HostPolicyAllows) { Reply(ctx.Sender, "The host does not allow client cheats.", true); return; }
            if (m.Args != null && m.Args.Length > EvLimits.MaxConsoleArgs) return;

            EnsureWrapped();
            Action<string[]> original = null;
            foreach (var cmd in AllCommands())
            {
                if (!string.Equals(F_name?.GetValue(cmd) as string, name, StringComparison.OrdinalIgnoreCase)) continue;
                original = _wrapped.TryGetValue(cmd, out var w) ? w.Original : F_callback?.GetValue(cmd) as Action<string[]>;
                break;
            }
            if (original == null) { Reply(ctx.Sender, $"'{name}' is not available on the host right now.", true); return; }

            CommandConsole.Log($"[ClimbTogether] {Sanitize(who)} ran: {name} {Sanitize(string.Join(" ", m.Args ?? Array.Empty<string>()))}");
            _executingForRemote = true;
            try { original(m.Args ?? Array.Empty<string>()); CommandConsole.hasCheated = true; Reply(ctx.Sender, $"'{name}' executed on the host.", false); }
            catch (Exception e) { CtLog.Error($"Events: forwarded command '{name}' from {who}", e); Reply(ctx.Sender, $"'{name}' failed on the host.", true); }
            finally { _executingForRemote = false; }
        }

        private static void Reply(byte peer, string text, bool error)
            => Net.Send(new EvConsoleReplyMsg { Text = text, Error = error }, Target.ToPeer(peer));

        internal static void OnReply(EvConsoleReplyMsg m, MessageContext ctx)
        {
            if (!Net.IsClient || !ctx.FromHost) return;
            string text = "[Host] " + Sanitize(m.Text);
            if (m.Error) CommandConsole.LogError(text); else CommandConsole.Log(text);
        }

        internal static void OnPolicy(EvCheatPolicyMsg m, MessageContext ctx)
        {
            if (!Net.IsClient || !ctx.FromHost) return;
            HostAllowsClientCheats = m.AllowClientCheats;
            HostGamemodeAllowsCheats = m.GamemodeAllowsCheats;
        }

        internal static EvCheatPolicyMsg CurrentPolicy() => new EvCheatPolicyMsg { AllowClientCheats = AllowClientCheats?.Value ?? false, GamemodeAllowsCheats = GamemodeAllowsCheats };

        /// <summary>Strips rich-text tags from remote text before it reaches the console.</summary>
        internal static string Sanitize(string s) => string.IsNullOrEmpty(s) ? "" : s.Replace('<', '‹').Replace('>', '›');

        // ---------------------------------------------------------------- ct_* commands
        internal static void EnsureRegistered()
        {
            var inst = CommandConsole.instance;
            if (inst == null || ReferenceEquals(inst, _registeredOn)) return;
            _registeredOn = inst; // RegisterCommand combines callbacks on re-registration: register once per instance
            try
            {
                CommandConsole.BuildCommand("ct_status", CmdStatus).NotCheat().Description("ClimbTogether: session status");
                CommandConsole.BuildCommand("ct_peers", CmdPeers).NotCheat().Description("ClimbTogether: list connected players (id, name, ping, loss)");
                CommandConsole.BuildCommand("ct_kick", CmdKick).NotCheat().Description("[name|id]: ClimbTogether host: kick a player");
                CommandConsole.BuildCommand("ct_netgraph", CmdNetGraph).NotCheat().Description("(enabled=toggle): ClimbTogether network graph overlay");
                CommandConsole.BuildCommand("ct_resync", CmdResync).NotCheat().Description("(name|id): ClimbTogether host: resend the full world state to one or all players");
                CommandConsole.BuildCommand("ct_events", CmdEvents).NotCheat().Description("ClimbTogether: list running session events");
            }
            catch (Exception e) { CtLog.Error("Events: registering console commands", e); }
        }

        private static void CmdStatus(string[] args)
        {
            if (!Net.Active) { CommandConsole.Log("ClimbTogether: not in a session."); return; }
            var sb = new StringBuilder();
            sb.Append("ClimbTogether: ").Append(Net.IsHost ? "HOST" : "CLIENT").Append(" peer #").Append(Net.LocalPeer)
              .Append(", ").Append(Net.PlayerCount).Append('/').Append(GameRules.MaxPlayers).Append(" players, time ").Append(Net.Time.ToString("F1"))
              .Append(", alive ").Append(PlayerRegistry.AliveCount)
              .Append(", events ").Append(EventsRuntime.Live.Count)
              .Append(", client cheats ").Append(Net.IsHost ? (HostPolicyAllows ? "allowed" : "blocked") : (HostAllowsClientCheats && HostGamemodeAllowsCheats ? "allowed" : "blocked"));
            CommandConsole.Log(sb.ToString());
        }

        private static void CmdPeers(string[] args)
        {
            if (!Net.Active) { CommandConsole.Log("ClimbTogether: not in a session."); return; }
            foreach (var p in Net.Peers)
                CommandConsole.Log($"#{p.Id} {Sanitize(p.Name)}{(p.IsHost ? " [host]" : "")}{(p.IsLocal ? " [you]" : "")} rtt {p.RttMs:F0} ms loss {p.Loss * 100f:F0}% {(p.InGame ? "in game" : "loading")}");
        }

        private static NetPeerInfo FindPeer(string arg)
        {
            if (string.IsNullOrEmpty(arg)) return null;
            if (byte.TryParse(arg.TrimStart('#'), out var id)) { var p = Net.GetPeer(id); if (p != null) return p; }
            return Net.Peers.FirstOrDefault(p => string.Equals(p.Name, arg, StringComparison.OrdinalIgnoreCase))
                ?? Net.Peers.FirstOrDefault(p => p.Name != null && p.Name.StartsWith(arg, StringComparison.OrdinalIgnoreCase));
        }

        private static void CmdKick(string[] args)
        {
            if (!Net.IsHost) { CommandConsole.LogError("ct_kick: only the host can kick."); return; }
            var p = FindPeer(args != null && args.Length > 0 ? string.Join(" ", args) : null);
            if (p == null) { CommandConsole.LogError("ct_kick: no such player. Use ct_peers."); return; }
            if (p.IsLocal || p.IsHost) { CommandConsole.LogError("ct_kick: cannot kick yourself."); return; }
            Net.Kick(p.Id, "Kicked by the host");
            CommandConsole.Log("Kicked " + Sanitize(p.ToString()));
        }

        private static void CmdNetGraph(string[] args)
        {
            bool v = !NetGraphRequested;
            if (args != null && args.Length > 0)
            {
                if (bool.TryParse(args[0], out var b)) v = b;
                else if (int.TryParse(args[0], out var i)) v = i != 0;
            }
            NetGraphRequested = v;
            try { NetGraphToggled?.Invoke(v); } catch (Exception e) { CtLog.Error("NetGraphToggled handler", e); }
            CommandConsole.Log("ct_netgraph " + (v ? "on" : "off"));
        }

        private static void CmdResync(string[] args)
        {
            if (!Net.IsHost) { CommandConsole.LogError("ct_resync: only the host can resync players."); return; }
            if (args != null && args.Length > 0)
            {
                var p = FindPeer(string.Join(" ", args));
                if (p == null || p.IsLocal) { CommandConsole.LogError("ct_resync: no such remote player."); return; }
                JoinSync.SendTo(p.Id);
                CommandConsole.Log("Resync sent to " + Sanitize(p.ToString()));
                return;
            }
            int n = 0;
            foreach (var p in Net.Peers) if (!p.IsLocal && !p.IsHost) { JoinSync.SendTo(p.Id); n++; }
            CommandConsole.Log($"Resync sent to {n} player(s).");
        }

        private static void CmdEvents(string[] args)
        {
            var d = EventsRuntime.LiveDict;
            if (d == null || d.Count == 0) { CommandConsole.Log("No session events running."); return; }
            foreach (var kv in d)
            {
                string extra = EventsRuntime.Live.TryGetValue(kv.Key, out var info) ? $" ({Net.Time - info.StartTime:F0}s, trigger #{info.TriggerPeer})" : "";
                CommandConsole.Log("- " + kv.Key + extra);
            }
        }
    }

    [HarmonyPatch(typeof(CommandConsole), "Awake")]
    internal static class CommandConsole_Awake_Patch
    {
        private static void Postfix() => EventsConsole.EnsureRegistered();
    }

    [HarmonyPatch(typeof(CommandConsole), nameof(CommandConsole.ExecuteCommand), typeof(string), typeof(bool), typeof(bool))]
    internal static class CommandConsole_ExecuteCommand_Patch
    {
        // The single choke point of every console line (typed, binds, aliases, delay, PrintToConsole, UT_CustomCommand).
        private static void Prefix()
        {
            if (!Net.Active) return;
            EventsConsole.EnsureWrapped();
        }
    }
}
