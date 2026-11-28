using System;
using System.Collections;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ClimbTogether.UI.Lobby
{
    /// <summary>
    /// Access to the vanilla gamemode screen. <c>UI_GamemodeScreen</c> (singleton, main menu only) hosts one
    /// <c>UI_GamemodeScreen_Panel</c> per gamemode; the panel's <c>gamemodeInfoPanel</c> is the overview page and its
    /// <c>newGameSettingsPanel</c> is the setup page (Settings, Trinkets &amp; Bindings, PLAY / BACK).
    /// </summary>
    internal static class GmScreen
    {
        public const string MenuScene = "Main-Menu";

        private static readonly AccessTools.FieldRef<UI_GamemodeScreen, UI_GamemodeScreen_Panel> _currentPanel =
            AccessTools.FieldRefAccess<UI_GamemodeScreen, UI_GamemodeScreen_Panel>("currentPanel");
        private static readonly AccessTools.FieldRef<UI_GamemodeScreen, M_Gamemode> _baseGamemode =
            AccessTools.FieldRefAccess<UI_GamemodeScreen, M_Gamemode>("baseGamemode");
        private static readonly System.Reflection.MethodInfo _updateActivation = AccessTools.Method(typeof(UI_TrinketPicker), "UpdateTrinketActivation");

        internal static bool InMenu => SceneManager.GetActiveScene().name == MenuScene;

        internal static UI_GamemodeScreen_Panel CurrentPanel()
        {
            var s = UI_GamemodeScreen.instance;
            return s != null ? _currentPanel(s) : null;
        }

        internal static M_Gamemode CurrentMode()
        {
            var s = UI_GamemodeScreen.instance;
            return s != null ? _baseGamemode(s) : null;
        }

        /// <summary>The gamemode window is open (Initialize shows it; CloseWindow makes it non-interactable and hides it).</summary>
        internal static bool IsOpen()
        {
            var s = UI_GamemodeScreen.instance;
            if (s == null || !s.gameObject.activeInHierarchy || CurrentPanel() == null) return false;
            var g = s.GetComponent<CanvasGroup>();
            return g == null || g.interactable;
        }

        /// <summary>
        /// The gamemode screen lives inside a main-menu page (UI_MenuScreen, the "Play" page) whose CanvasGroup is only
        /// interactable after its UI_MenuButton opened it. A client mirroring the host from another page (e.g. the main
        /// menu root) would show the setup screen without any clickable control, so open that page the vanilla way
        /// first. Returns true when it had to open it.
        /// </summary>
        internal static bool EnsureMenuPageOpen()
        {
            var s = UI_GamemodeScreen.instance;
            if (s == null) return false;
            var page = s.GetComponentInParent<UI_MenuScreen>(true);
            if (page == null) return false;
            var g = page.GetComponent<CanvasGroup>();
            if (g == null || g.interactable) return false;
            var menu = page.GetComponentInParent<UI_Menu>(true);
            UI_MenuButton button = null;
            if (menu != null) foreach (var b in menu.menuButtons) if (b != null && b.screen == page) { button = b; break; }
            if (button != null) button.OpenScreen(); else page.Open();
            return true;
        }

        /// <summary>Ancestors whose CanvasGroup blocks input to <paramref name="t"/> (diagnostics; empty when clickable).</summary>
        internal static string BlockingGroups(Transform t)
        {
            var sb = new System.Text.StringBuilder();
            for (var p = t; p != null; p = p.parent)
            {
                var g = p.GetComponent<CanvasGroup>();
                if (g == null) continue;
                if (!g.interactable || !g.blocksRaycasts) sb.Append($" {p.name}(interactable={g.interactable} raycasts={g.blocksRaycasts})");
                if (g.ignoreParentGroups) break;
            }
            return sb.ToString();
        }

        internal static bool SetupPageShown(UI_GamemodeScreen_Panel panel) =>
            panel != null && panel.newGameSettingsPanel != null && panel.newGameSettingsPanel.activeSelf;

        /// <summary>What the local gamemode screen shows right now.</summary>
        internal static Networking.LobbyScreen LocalScreen(out M_Gamemode mode)
        {
            mode = null;
            if (!InMenu || !IsOpen()) return Networking.LobbyScreen.None;
            mode = CurrentMode();
            if (mode == null) return Networking.LobbyScreen.None;
            return SetupPageShown(CurrentPanel()) ? Networking.LobbyScreen.Setup : Networking.LobbyScreen.Info;
        }

        internal static UI_TrinketPicker Picker(UI_GamemodeScreen_Panel panel = null)
        {
            if (panel == null) panel = CurrentPanel();
            return panel != null ? panel.GetComponentInChildren<UI_TrinketPicker>(true) : null;
        }

        internal static void RefreshPickerActivation(UI_TrinketPicker picker)
        {
            try { _updateActivation?.Invoke(picker, null); } catch (Exception e) { CtLog.Debug("[Lobby] picker refresh: " + e.Message); }
        }

        // ------------------------------------------------------------------ asset lookup

        private static Dictionary<string, Trinket> _trinkets;
        private static Dictionary<string, M_Gamemode> _modes;

        /// <summary>Exact asset-name lookup (CL_AssetManager.GetTrinketAsset matches substrings).</summary>
        internal static Trinket FindTrinket(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            if (_trinkets == null || _trinkets.Count == 0)
            {
                _trinkets = new Dictionary<string, Trinket>();
                foreach (var t in LobbyDev.AllTrinkets()) if (!_trinkets.ContainsKey(t.name)) _trinkets[t.name] = t;
            }
            return _trinkets.TryGetValue(name, out var r) ? r : null;
        }

        internal static M_Gamemode FindGamemode(string assetName)
        {
            if (string.IsNullOrEmpty(assetName)) return null;
            if (_modes == null || _modes.Count == 0)
            {
                _modes = new Dictionary<string, M_Gamemode>();
                foreach (var g in LobbyDev.AllGamemodes()) if (!_modes.ContainsKey(g.name)) _modes[g.name] = g;
            }
            return _modes.TryGetValue(assetName, out var r) ? r : null;
        }

        internal static bool AssetsReady()
        {
            try { return AccessTools.Field(typeof(CL_AssetManager), "databases")?.GetValue(null) is ICollection c && c.Count > 0; }
            catch { return false; }
        }

        /// <summary>True when the trinket is offered by this gamemode (its TrinketList).</summary>
        internal static bool Offered(M_Gamemode mode, Trinket t)
        {
            var list = mode != null ? mode.availableTrinkets : null;
            if (list == null || t == null) return false;
            return (t.isBinding ? list.bindings : list.trinkets)?.Contains(t) == true;
        }

        /// <summary>The score multiplier the setup screen shows for a loadout: (1 + bindings) × (1 + trinkets).</summary>
        internal static float Multiplier(IEnumerable<Trinket> loadout)
        {
            var list = new List<Trinket>();
            foreach (var t in loadout) if (t != null) list.Add(t);
            var sc = global::Trinket.CalculateScoreFromTrinkets(list);
            return (1f + sc.bindingValue) * (1f + sc.trinketValue);
        }
    }
}
