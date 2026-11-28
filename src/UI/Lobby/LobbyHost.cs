using System.Collections.Generic;
using System.Linq;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.UI.Lobby
{
    /// <summary>
    /// Host side of the gamemode lobby: watches the host's own gamemode screen (polled, no patches needed), keeps the
    /// roster (ready / on the screen / loadout multiplier per client) and broadcasts <see cref="LobbyStateMsg"/>.
    /// PLAY waits for every client to be ready; with players not ready the first press only warns.
    /// </summary>
    internal static class LobbyHost
    {
        private sealed class Client
        {
            public bool Ready, InScreen;
            public float Mult;
            public List<string> Loadout = new List<string>();
        }

        private static readonly Dictionary<byte, Client> _clients = new Dictionary<byte, Client>();
        internal static readonly LobbyState State = new LobbyState();
        private static readonly StartAnyway _anyway = new StartAnyway();
        private static float _nextPoll;
        private static bool _dirty, _starting;
        private static string _sig = "";
        private static float _hostMult = 1f;

        internal static bool WarningArmed => _anyway.Armed(Time.unscaledTime);

        internal static void Counts(out int ready, out int clients) => LobbyRules.Count(State.Members, NetConst.HostPeer, out ready, out clients);

        internal static void Update()
        {
            if (!Net.IsHost) return;
            float now = Time.unscaledTime;
            if (now >= _nextPoll)
            {
                _nextPoll = now + 0.1f;
                Poll();
            }
            if (_dirty) Broadcast();
        }

        private static void Poll()
        {
            var screen = GmScreen.LocalScreen(out var mode);
            if (_starting)
            {
                if (GmScreen.InMenu) { screen = LobbyScreen.Starting; mode = GmScreen.FindGamemode(State.ModeAsset); }
                else _starting = false;
            }
            // In a run the lobby still carries the run's mode and host-only bindings (late joiners apply them).
            if (!GmScreen.InMenu) mode = CL_GameManager.gamemode;
            string asset = mode != null ? mode.name : "";

            if (screen == LobbyScreen.Setup && (State.Screen != LobbyScreen.Setup || asset != State.ModeAsset))
            {
                State.Epoch++;
                ResetReady(null);
                CtLog.Info($"[Lobby] host opened the {asset} setup screen (epoch {State.Epoch})");
            }
            else if (State.Screen == LobbyScreen.Setup && screen != LobbyScreen.Setup && screen != LobbyScreen.Starting)
            {
                ResetReady(null);
                CtLog.Info($"[Lobby] host left the setup screen ({screen})");
            }

            var settings = mode != null ? ActiveSettingIds(mode) : new List<string>();
            var hostOnly = mode != null ? Loadouts.HostOnlyOf(Loadouts.Saved(mode), mode) : new List<string>();
            string sig = asset + "|" + string.Join(",", settings) + "|" + string.Join(",", hostOnly);
            if (sig != _sig)
            {
                if (screen == LobbyScreen.Setup && State.Screen == LobbyScreen.Setup && asset == State.ModeAsset)
                {
                    State.SettingsRev++;
                    ResetReady("the host changed the settings");
                    CtLog.Info($"[Lobby] host settings now [{string.Join(",", settings)}] host-only bindings [{string.Join(",", hostOnly)}] (rev {State.SettingsRev})");
                }
                _sig = sig;
                _dirty = true;
            }
            if (screen != State.Screen || asset != State.ModeAsset) _dirty = true;

            float mult = 1f;
            if (screen == LobbyScreen.Setup)
            {
                var picker = GmScreen.Picker();
                if (picker != null) mult = GmScreen.Multiplier(picker.selectedTrinkets);
            }
            if (Mathf.Abs(mult - _hostMult) > 0.004f) { _hostMult = mult; _dirty = true; }

            State.Screen = screen;
            State.ModeAsset = asset;
            State.ModeName = mode != null ? mode.gamemodeName : "";
            State.Settings = settings;
            State.HostOnly = hostOnly;
        }

        /// <summary>Gamemode setting ids active for the mode in the host's save (hardmode, ironknuckle, competitive...).</summary>
        internal static List<string> ActiveSettingIds(M_Gamemode mode)
        {
            var r = new List<string>();
            if (mode.gamemodeSettings == null) return r;
            foreach (var s in mode.gamemodeSettings)
                if (s != null && !string.IsNullOrEmpty(s.id) && mode.HasActiveSetting(s.id)) r.Add(s.id);
            return r;
        }

        private static void ResetReady(string why)
        {
            bool any = false;
            foreach (var c in _clients.Values) { if (c.Ready) any = true; c.Ready = false; }
            _anyway.Disarm();
            _dirty = true;
            if (any && why != null) CtLog.Info("[Lobby] ready players reset: " + why);
        }

        private static void Rebuild()
        {
            State.Members.Clear();
            State.Members.Add(new LobbyMember { Peer = NetConst.HostPeer, Ready = true, InScreen = State.Screen == LobbyScreen.Setup, Mult = _hostMult });
            foreach (var p in Net.Peers)
            {
                if (p.IsLocal || p.Id == NetConst.HostPeer) continue;
                if (!_clients.TryGetValue(p.Id, out var c)) _clients[p.Id] = c = new Client();
                State.Members.Add(new LobbyMember { Peer = p.Id, Ready = c.Ready, InScreen = c.InScreen, Mult = c.Ready ? c.Mult : 0f });
            }
        }

        private static void Broadcast()
        {
            _dirty = false;
            Rebuild();
            Net.Send(new LobbyStateMsg { State = State }, Target.Others);
        }

        internal static void SendTo(byte peer)
        {
            Rebuild();
            Net.Send(new LobbyStateMsg { State = State }, Target.ToPeer(peer));
        }

        internal static void OnReady(LobbyReadyMsg m, MessageContext ctx)
        {
            if (!Net.IsHost || ctx.Sender == NetConst.HostPeer || Net.GetPeer(ctx.Sender) == null) return;
            if (!_clients.TryGetValue(ctx.Sender, out var c)) _clients[ctx.Sender] = c = new Client();
            bool current = State.Screen == LobbyScreen.Setup && m.Epoch == State.Epoch && m.ModeAsset == State.ModeAsset;
            bool wasReady = c.Ready;
            c.InScreen = current && m.InScreen;
            if (!m.Ready || !current || m.SettingsRev != State.SettingsRev)
            {
                c.Ready = false;
            }
            else
            {
                var mode = GmScreen.FindGamemode(State.ModeAsset);
                if (Loadouts.Validate(mode, m.Loadout, State.HostOnly, mode != null && mode.IsIronKnuckle(), out var clean, out float mult, out string why))
                {
                    c.Ready = true; c.Loadout = clean; c.Mult = mult;
                }
                else
                {
                    c.Ready = false;
                    CtLog.Warn($"[Lobby] READY from peer {ctx.Sender} refused: {why}");
                }
            }
            if (c.Ready != wasReady)
            {
                Counts(out _, out _);
                CtLog.Info($"[Lobby] peer {ctx.Sender} {(c.Ready ? "READY" : "not ready")} (loadout [{string.Join(",", c.Loadout)}] x{c.Mult:0.##}); {CountText()}");
            }
            _dirty = true;
        }

        private static string CountText()
        {
            Rebuild();
            Counts(out int r, out int n);
            return $"ready {r}/{n}";
        }

        /// <summary>Host PLAY on the setup screen. False = blocked (warning shown, a second press starts anyway).</summary>
        internal static bool AllowPlay()
        {
            if (!Net.IsHost || State.Screen != LobbyScreen.Setup) return true;
            Rebuild();
            Counts(out int ready, out int clients);
            if (clients == 0) return true;
            if (_anyway.Press(ready, clients, Time.unscaledTime))
            {
                _starting = true;
                State.Screen = LobbyScreen.Starting;
                Broadcast();
                CtLog.Info($"[Lobby] host starts the run ({ready}/{clients} ready)");
                return true;
            }
            CtLog.Info($"[Lobby] PLAY with {ready}/{clients} ready: warned (press again to start anyway)");
            Toasts.Show($"{ready}/{clients} ready - press PLAY again to start anyway");
            return false;
        }

        internal static void PeerJoined(NetPeerInfo p)
        {
            if (!Net.IsHost || p == null || p.IsLocal) return;
            _clients[p.Id] = new Client();
            Rebuild();
            SendTo(p.Id);
            _dirty = true;
        }

        internal static void PeerLeft(NetPeerInfo p)
        {
            if (p == null) return;
            if (_clients.Remove(p.Id) && Net.IsHost)
            {
                CtLog.Info($"[Lobby] peer {p.Id} left the lobby; {CountText()}");
                _dirty = true;
            }
        }

        internal static void Reset()
        {
            _clients.Clear();
            _starting = false;
            _sig = "";
            _anyway.Disarm();
            State.Screen = LobbyScreen.None;
            State.ModeAsset = State.ModeName = "";
            State.Settings = new List<string>();
            State.HostOnly = new List<string>();
            State.Members.Clear();
        }

        internal static string Describe()
        {
            Counts(out int r, out int n);
            return $"host screen={State.Screen} mode={State.ModeAsset} epoch={State.Epoch} rev={State.SettingsRev} settings=[{string.Join(",", State.Settings)}] hostOnly=[{string.Join(",", State.HostOnly)}] ready={r}/{n} armed={WarningArmed} " +
                   string.Join(" ", _clients.Select(kv => $"#{kv.Key}:{(kv.Value.Ready ? "R" : "-")}{(kv.Value.InScreen ? "S" : "")}[{string.Join(",", kv.Value.Loadout)}]"));
        }
    }
}
