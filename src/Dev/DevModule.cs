using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Text;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ClimbTogether.Dev
{
    public sealed partial class DevModule : CtModule
    {
        public override string Name => "Dev";
        public override int Order => 1000;

        private string _autoplay;
        private int _waitPeers = 1;
        private bool _selftest;
        private float _quitAfter = -1f;
        private bool _autoplayDone;
        private float _nextStatus;
        private float _menuSince = -1f;
        private float _gameSince = -1f;
        private readonly System.Collections.Generic.List<(float t, string action)> _script = new System.Collections.Generic.List<(float, string)>();
        private int _scriptPos;
        private readonly System.Collections.Generic.List<(float t, string action)> _menuScript = new System.Collections.Generic.List<(float, string)>();
        private int _menuScriptPos;
        private float _firstMenuAt = -1f;
        private static readonly System.Collections.Generic.List<(double at, string action)> _atNetTime = new System.Collections.Generic.List<(double, string)>();

        public override void Init()
        {
            var args = CommandLine.Args;
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i].ToLowerInvariant();
                string next = i + 1 < args.Length && !args[i + 1].StartsWith("-") ? args[i + 1] : null;
                switch (a)
                {
                    case "-ct-autoplay": _autoplay = next ?? ""; break;
                    case "-ct-wait-peers": if (int.TryParse(next, out int n)) _waitPeers = Mathf.Clamp(n, 1, NetConst.MaxPlayers); break;
                    case "-ct-selftest": _selftest = true; break;
                    case "-ct-fps": if (int.TryParse(next, out int fps)) QuietTest.Fps = Mathf.Clamp(fps, 5, 240); break;
                    case "-ct-res": QuietTest.ParseRes(next); break;
                    case "-ct-do":
                        if (next == null) break;
                        foreach (var part in next.Split(';'))
                        {
                            int c = part.IndexOf(':');
                            if (c > 0 && float.TryParse(part.Substring(0, c), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float t))
                                _script.Add((t, part.Substring(c + 1).Trim()));
                        }
                        _script.Sort((x, y) => x.t.CompareTo(y.t));
                        break;
                    case "-ct-menu-do":
                        if (next == null) break;
                        foreach (var part in next.Split(';'))
                        {
                            int c = part.IndexOf(':');
                            if (c > 0 && float.TryParse(part.Substring(0, c), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float t))
                                _menuScript.Add((t, part.Substring(c + 1).Trim()));
                        }
                        _menuScript.Sort((x, y) => x.t.CompareTo(y.t));
                        break;
                    case "-ct-quit-after": if (float.TryParse(next, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float s)) _quitAfter = s; break;
                }
            }
            if (_autoplay != null || _selftest || _quitAfter > 0)
                CtLog.Info($"[Dev] autoplay={(_autoplay ?? "off")} waitPeers={_waitPeers} selftest={_selftest} quitAfter={_quitAfter}");
        }

        public override void OnSceneLoaded(string sceneName)
        {
            _menuSince = sceneName == NetScene.Menu ? Time.realtimeSinceStartup : -1f;
            if (sceneName == NetScene.Menu && _firstMenuAt < 0f) _firstMenuAt = Time.realtimeSinceStartup;
            if (sceneName == NetScene.GameMain || sceneName == "Playground") { _gameSince = Time.realtimeSinceStartup; _scriptPos = 0; } else _gameSince = -1f;
            if (_selftest) CtLog.Info($"[SelfTest] scene loaded: {sceneName}");
        }

        public override void LateUpdate() => QuietTest.Tick();

        public override void Update()
        {
            float now = Time.realtimeSinceStartup;
            QuietTest.Tick();
            if (_quitAfter > 0 && now > _quitAfter)
            {
                CtLog.Info("[Dev] quit-after reached, quitting");
                _quitAfter = -1f;
                Application.Quit();
            }

            if (_selftest && now >= _nextStatus)
            {
                _nextStatus = now + 5f;
                CtLog.Info("[SelfTest] " + Status());
            }

            if (_autoplay != null && !_autoplayDone && _menuSince > 0 && now - _menuSince > 3f) TryAutoplay();

            while (_firstMenuAt > 0 && _menuScriptPos < _menuScript.Count && now - _firstMenuAt >= _menuScript[_menuScriptPos].t)
                RunAction(_menuScript[_menuScriptPos++].action);
            while (_gameSince > 0 && _scriptPos < _script.Count && now - _gameSince >= _script[_scriptPos].t)
                RunAction(_script[_scriptPos++].action);
            for (int i = _atNetTime.Count - 1; i >= 0; i--)
                if (Net.Time >= _atNetTime[i].at) { var a = _atNetTime[i].action; _atNetTime.RemoveAt(i); CtLog.Info($"[Dev] (net time {Net.Time:F3})"); RunAction(a); }
        }

        internal static void RunAction(string action)
        {
            CtLog.Info("[Dev] action: " + action);
            try
            {
                var parts = action.Split(' ');
                var player = ENT_Player.GetPlayer();
                if ((parts[0] == "host" || parts[0] == "client") && parts.Length > 1)
                {
                    if ((parts[0] == "host") == Net.IsHost) RunAction(action.Substring(parts[0].Length + 1));
                    return;
                }
                if (RunTeleport(action, parts, player) || RunInteract(action, parts, player) || RunEntities(action, parts, player) || RunItems(action, parts, player) || RunHands(action, parts, player) || RunWorld(action, parts, player) || RunProbes(action, parts, player)) return;
                switch (parts[0])
                {
                    default:
                        string grab = player != null ? PlayerGrabDev.Run(parts, player) : null;
                        if (grab != null) { CtLog.Info("[Dev] " + parts[0] + ": " + grab); break; }
                        string itemDev = player != null ? ItemsDev.Run(parts, player) : null;
                        if (itemDev != null) { CtLog.Info("[Dev] " + parts[0] + ": " + itemDev); break; }
                        string flow = WorldFlowDev.Run(parts, player);
                        if (flow != null) { CtLog.Info("[Dev] " + parts[0] + ": " + flow); break; }
                        string creature = player != null ? CreatureDev.Run(parts, player) : null;
                        if (creature != null) { CtLog.Info("[Dev] " + parts[0] + ": " + creature); break; }
                        string eco = EconomyDev.Run(parts, player); if (eco != null) { CtLog.Info("[Dev] " + parts[0] + ": " + eco); break; }
                        string hitKeys = ImpactDev.Run(parts, player) ?? KeyBindsDev.Run(parts); if (hitKeys != null) { CtLog.Info("[Dev] " + parts[0] + ": " + hitKeys); break; }
                        string split = SplitDev.Run(parts, player); if (split != null) { CtLog.Info("[Dev] " + parts[0] + ": " + split); break; }
                        string massDev = MassDev.Run(parts, player); if (massDev != null) { CtLog.Info("[Dev] " + parts[0] + ": " + massDev); break; }
                        string doorSw = DoorSwitchDev.Run(parts, player); if (doorSw != null) { CtLog.Info("[Dev] " + parts[0] + ": " + doorSw); break; }
                        string lever = LeverDev.Run(parts, player); if (lever != null) { CtLog.Info("[Dev] " + parts[0] + ": " + lever); break; }
                        string rejoin = RejoinDev.Run(parts, player); if (rejoin != null) { CtLog.Info("[Dev] " + parts[0] + ": " + rejoin); break; }
                        string ride = RideDev.Run(parts, player); if (ride != null) { CtLog.Info("[Dev] " + parts[0] + ": " + ride); break; }
                        string ui = UiDev.Run(parts); if (ui != null) { CtLog.Info("[Dev] " + parts[0] + ": " + ui); break; }
                        if (!VoiceDev.Run(parts))CtLog.Warn("[Dev] unknown action " + action);
                        break;
                }
            }
            catch (Exception e) { CtLog.Error("[Dev] action failed: " + action, e); }
        }

        public static string Status()
        {
            var sb = new StringBuilder();
            sb.Append($"scene={SceneManager.GetActiveScene().name} t={Net.Time:F1} ");
            sb.Append($"session={SessionControl.State} host={Net.IsHost} me={Net.LocalPeer} ");
            sb.Append("peers=[").Append(string.Join(",", Net.Peers.Select(p => $"{p.Id}:{p.Name}:{p.RttMs:F0}ms{(p.InGame ? ":in" : "")}"))).Append("] ");
            sb.Append("players=[").Append(string.Join(",", PlayerRegistry.All.Select(p => $"{p.Peer}:{(p.Alive ? "A" : "D")}@{p.Position.y:F1}/L{p.Level}"))).Append("] ");
            sb.Append($"levels={LevelSpace.Levels.Count} objs={Replicator.Objects.Count}");
            foreach (var d in Diagnostics.All())
            {
                try { sb.Append(" | ").Append(d.Name).Append(": ").Append(d.Describe()); }
                catch (Exception e) { sb.Append(" | ").Append(d.Name).Append(": ERR ").Append(e.GetType().Name); }
            }
            return sb.ToString();
        }

    }
}

