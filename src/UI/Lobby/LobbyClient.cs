using System;
using System.Collections.Generic;
using System.Linq;
using ClimbTogether.Game.World;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.UI.Lobby
{
    internal static class LobbyClient
    {
        internal static LobbyState Remote;
        internal static bool Ready;
        internal static bool Programmatic;
        internal static bool InFreshStart;
        internal static M_Gamemode FreshMode;

        private static bool _dismissed;
        private static uint _dismissedEpoch;
        private static List<string> _locked;
        private static string _lockedMode;
        private static bool _sentReady, _sentInScreen, _forceSend;
        private static uint _sentEpoch, _sentRev;
        private static float _nextTick, _readySentAt = -1f, _nextOpenTry;
        private static bool _uiDirty, _settingsDirty;
        private static int _openFailures;
        private static LobbyState _overrideFor;

        internal static M_Gamemode HostMode => Remote != null ? GmScreen.FindGamemode(Remote.ModeAsset) : null;

        internal static bool Governs(M_Gamemode mode) =>
            Net.IsClient && Remote != null && Remote.Screen != LobbyScreen.None && mode != null && mode.name == Remote.ModeAsset;

        internal static bool OnHostSetup()
        {
            if (Remote == null) return false;
            return GmScreen.LocalScreen(out var m) == LobbyScreen.Setup && m != null && m.name == Remote.ModeAsset;
        }

        internal static void OnState(LobbyStateMsg msg, MessageContext ctx)
        {
            if (!Net.IsClient || !ctx.FromHost || msg.State == null) return;
            var prev = Remote;
            var s = msg.State;
            Remote = s;
            bool newEpoch = prev == null || prev.Epoch != s.Epoch || prev.ModeAsset != s.ModeAsset;
            bool newRev = !newEpoch && prev.SettingsRev != s.SettingsRev;
            if (newEpoch) { _locked = null; _dismissed = false; }
            if (Ready && (newEpoch || newRev))
            {
                Unready();
                if (newRev) Toasts.Show("The host changed the settings: press READY again");
            }
            else if (Ready && s.Screen != LobbyScreen.Setup && s.Screen != LobbyScreen.Starting)
            {
                if (prev != null && prev.Screen == LobbyScreen.Starting) Ready = false; else Unready();
            }
            if (s.Screen == LobbyScreen.Starting && (prev == null || prev.Screen != LobbyScreen.Starting)) LockCurrentSelection();
            if (prev == null || prev.Screen != s.Screen || prev.ModeAsset != s.ModeAsset)
                CtLog.Info($"[Lobby] host screen {s.Screen} {s.ModeAsset} (epoch {s.Epoch}) settings [{string.Join(",", s.Settings)}] host-only [{string.Join(",", s.HostOnly)}]");
            if (prev == null || newEpoch || prev.WorldSignature() != s.WorldSignature()) _uiDirty = true;
            if (prev == null || newEpoch || string.Join(",", prev.Settings) != string.Join(",", s.Settings)) _settingsDirty = true;
            if (newEpoch || newRev) _forceSend = true;
            UpdateOverride();
            CheckRefused();
        }

        internal static void OnRefused(LobbyRefusedMsg m, MessageContext ctx)
        {
            if (!Net.IsClient || !ctx.FromHost || !Ready) return;
            Unready();
            CtLog.Info("[Lobby] the host refused this loadout: " + m.Reason);
            Toasts.Error("The host refused your loadout: " + m.Reason);
        }

        private static void CheckRefused()
        {
            var me = Remote?.Member(Net.LocalPeer);
            if (!Ready || !_sentReady || !me.HasValue || me.Value.Ready || _readySentAt <= 0f || Time.unscaledTime - _readySentAt <= 2f) return;
            Unready();
            Toasts.Error("The host refused your loadout; check it and press READY again");
        }

        private static void UpdateOverride()
        {
            var s = Remote;
            if (s == null || s.Screen == LobbyScreen.None || !NetScene.InMenu || string.IsNullOrEmpty(s.ModeName)) { ConfigOverride.MenuOverride = null; _overrideFor = null; return; }
            if (ReferenceEquals(_overrideFor, s) && ConfigOverride.MenuOverride != null) return;
            _overrideFor = s;
            var cfg = new SessionConfig { GamemodeAsset = s.ModeAsset, GamemodeName = s.ModeName, ActiveSettings = new List<string>(s.Settings) };
            cfg.Hardmode = s.Settings.Contains("hardmode");
            cfg.IronKnuckle = s.Settings.Contains("ironknuckle");
            cfg.Competitive = s.Settings.Contains("competitive");
            ConfigOverride.MenuOverride = cfg;
        }

        internal static void Update()
        {
            if (!Net.IsClient || Remote == null) return;
            float now = Time.unscaledTime;
            if (now < _nextTick) return;
            _nextTick = now + 0.1f;
            UpdateOverride();
            CheckRefused();
            if (!NetScene.InMenu || !GameAssets.Ready || UI_GamemodeScreen.instance == null) return;

            var mode = HostMode;
            switch (Remote.Screen)
            {
                case LobbyScreen.Setup:
                case LobbyScreen.Starting:
                    if (mode != null && mode.useGamemodeSettings && !(_dismissed && _dismissedEpoch == Remote.Epoch)) EnsureSetup(mode, now);
                    break;
                case LobbyScreen.Info:
                    if (OnHostSetup()) Drive(() => GmScreen.CurrentPanel().CloseSettingsPanel(), "host went back: closing the setup page");
                    break;
                case LobbyScreen.None:
                    if (mode != null && GmScreen.IsOpen() && GmScreen.CurrentMode() == mode)
                    {
                        if (OnHostSetup()) Drive(() => GmScreen.CurrentPanel().CloseSettingsPanel(), "host closed the gamemode: closing the setup page");
                        Drive(() => UI_GamemodeScreen.instance.CloseWindow(), "host closed the gamemode: closing the window");
                    }
                    break;
            }

            bool inScreen = OnHostSetup();
            if (_uiDirty && inScreen) { _uiDirty = false; RefreshUi(); }
            if (Ready && !inScreen) Unready();
            SendIfChanged(inScreen);
        }

        private static void Drive(Action a, string what)
        {
            CtLog.Info("[Lobby] " + what);
            Programmatic = true;
            try { a(); }
            catch (Exception e) { CtLog.Warn("[Lobby] " + what + ": " + e.Message); }
            finally { Programmatic = false; }
        }

        private static void EnsureSetup(M_Gamemode mode, float now)
        {
            if (GmScreen.EnsureMenuPageOpen()) CtLog.Info("[Lobby] opened the main menu's gamemode page (the setup screen is only clickable there)");
            if (!GmScreen.IsOpen() || GmScreen.CurrentMode() != mode)
            {
                if (now < _nextOpenTry) return;
                Drive(() => UI_GamemodeScreen.instance.Initialize(mode), $"host opened {mode.name}: opening its setup screen");
                _uiDirty = true;
                if (!GmScreen.IsOpen())
                {
                    _openFailures++;
                    _nextOpenTry = now + 2f;
                    if (_openFailures == 3) CtLog.Warn("[Lobby] could not open the gamemode screen (menu not ready?)");
                    return;
                }
                _openFailures = 0;
            }
            var panel = GmScreen.CurrentPanel();
            if (panel != null && !GmScreen.SetupPageShown(panel))
            {
                Drive(() => panel.StartNewGame(), "showing the setup page");
                _uiDirty = true;
            }
        }

        private static void RefreshUi()
        {
            var panel = GmScreen.CurrentPanel();
            var screen = UI_GamemodeScreen.instance;
            if (panel == null || screen == null) return;
            bool settings = _settingsDirty;
            _settingsDirty = false;
            Drive(() =>
            {
                if (settings) panel.FillSettings();
                screen.RefreshCurrentGamemode();
                SettingsManager.RefreshSettings();
                var picker = GmScreen.Picker(panel);
                if (picker != null) PickerRules.ApplyHostOnly(picker);
            }, "applying the host's settings to the setup screen");
        }

        private static void SendIfChanged(bool inScreen)
        {
            var r = Remote;
            if (!_forceSend && Ready == _sentReady && inScreen == _sentInScreen && r.Epoch == _sentEpoch && r.SettingsRev == _sentRev) return;
            _forceSend = false;
            _sentReady = Ready; _sentInScreen = inScreen; _sentEpoch = r.Epoch; _sentRev = r.SettingsRev;
            if (Ready) _readySentAt = Time.unscaledTime;
            Net.Send(new LobbyReadyMsg
            {
                Epoch = r.Epoch, SettingsRev = r.SettingsRev, Ready = Ready, InScreen = inScreen,
                ModeAsset = r.ModeAsset, Loadout = Ready && _locked != null ? _locked : new List<string>(),
            }, Target.Host);
        }


        internal static void ToggleReady()
        {
            if (Remote == null || Remote.Screen != LobbyScreen.Setup || !OnHostSetup())
            {
                Toasts.Show("Waiting for the host to open this gamemode");
                return;
            }
            if (Ready)
            {
                Unready();
                CtLog.Info("[Lobby] UNREADY");
            }
            else
            {
                var picker = GmScreen.Picker();
                var names = picker != null
                    ? picker.selectedTrinkets.Where(t => t != null && !LoadoutRules.IsHostOnly(t)).Select(t => t.name).Distinct().ToList()
                    : new List<string>();
                _locked = names;
                _lockedMode = Remote.ModeAsset;
                Ready = true;
                CtLog.Info($"[Lobby] READY with [{string.Join(",", names)}] (+ host [{string.Join(",", Remote.HostOnly)}])");
                SaveChoices();
            }
            _nextTick = 0f;
        }

        internal static void OnUserLeft(string how)
        {
            if (Programmatic || Remote == null || Remote.Screen == LobbyScreen.None) return;
            if (!_dismissed || _dismissedEpoch != Remote.Epoch)
            {
                CtLog.Info($"[Lobby] left the host's setup screen ({how})");
                if (Remote.Screen == LobbyScreen.Setup)
                    Toasts.Show($"You left the lobby. To rejoin: {Remote.ModeName}, then New Game");
            }
            _dismissed = true;
            _dismissedEpoch = Remote.Epoch;
            Unready();
            _nextTick = 0f;
        }

        internal static bool AllowStartNewGame(M_Gamemode mode)
        {
            if (Programmatic) return true;
            if (Remote == null || Remote.Screen != LobbyScreen.Setup)
            {
                Toasts.Show("The host chooses the gamemode; wait for the host's setup screen");
                return false;
            }
            if (mode == null || mode.name != Remote.ModeAsset)
            {
                Toasts.Show($"The host chose {Remote.ModeName}");
                return false;
            }
            _dismissed = false;
            return true;
        }

        internal static void LoadoutChanged()
        {
            if (Programmatic || !Ready) return;
            Unready();
            Toasts.Show("Loadout changed: press READY again");
            _nextTick = 0f;
        }

        private static void SaveChoices()
        {
            if (StatManager.instance == null) return;
            ProgressionGuards.MenuChoicesSave = true;
            try { StatManager.instance.SaveStats(); }
            catch (Exception e) { CtLog.Warn("[Lobby] saving the loadout: " + e.Message); }
            finally { ProgressionGuards.MenuChoicesSave = false; }
        }

        private static void LockCurrentSelection()
        {
            if (Ready || !OnHostSetup()) return;
            var picker = GmScreen.Picker();
            if (picker == null) return;
            _locked = picker.selectedTrinkets.Where(t => t != null && !LoadoutRules.IsHostOnly(t)).Select(t => t.name).Distinct().ToList();
            _lockedMode = Remote.ModeAsset;
            CtLog.Info($"[Lobby] the host started without our READY: using the selection on screen [{string.Join(",", _locked)}]");
        }

        private static void Unready()
        {
            Ready = false;
            _locked = null;
        }


        internal static List<string> EffectiveLoadout(List<string> saved, M_Gamemode mode)
        {
            if (mode == null || mode.name == NetScene.MenuGamemode || mode.gamemodeScene == NetScene.Menu) return saved;
            string asset = mode.name;
            var basis = _locked != null && _lockedMode == asset ? _locked : (saved ?? new List<string>());
            var r = basis.Where(n => !Loadouts.IsHostOnly(n)).ToList();
            if (Remote != null && Remote.ModeAsset == asset)
            {
                r = Loadouts.Sanitize(mode, r, Remote.HostOnly, Remote.Settings);
                foreach (var h in Remote.HostOnly) if (!r.Contains(h)) r.Add(h);
            }
            CtLog.Info($"[Lobby] run start loadout ({(basis == _locked ? "from the lobby" : "saved")}): [{string.Join(",", r)}]");
            return r;
        }

        internal static void SceneLoaded(string scene)
        {
            Ready = false;
            _uiDirty = true;
            _settingsDirty = true;
            _forceSend = true;
            if (scene != NetScene.Menu) ConfigOverride.MenuOverride = null;
        }

        internal static void Reset()
        {
            Remote = null;
            Ready = false;
            _locked = null;
            _dismissed = false;
            _sentReady = _sentInScreen = false;
            ConfigOverride.MenuOverride = null;
        }

        internal static string Describe()
        {
            if (Remote == null) return "client: no lobby";
            var me = Remote.Member(Net.LocalPeer);
            LobbyRules.Count(Remote.Members, NetConst.HostPeer, out int r, out int n);
            return $"client hostScreen={Remote.Screen} mode={Remote.ModeAsset} epoch={Remote.Epoch} rev={Remote.SettingsRev} settings=[{string.Join(",", Remote.Settings)}] hostOnly=[{string.Join(",", Remote.HostOnly)}] " +
                   $"onSetup={OnHostSetup()} ready={Ready} hostSaysReady={(me.HasValue && me.Value.Ready)} dismissed={_dismissed} roster={r}/{n} locked=[{string.Join(",", _locked ?? new List<string>())}]";
        }
    }
}
