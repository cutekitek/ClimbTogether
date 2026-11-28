using System;
using UnityEngine;

namespace ClimbTogether.UI.Lobby
{
    /// <summary>Scripted user input on the vanilla setup screen (dev actions): the same paths a click takes.</summary>
    internal static class LobbyActions
    {
        internal static UI_TrinketPicker Picker()
        {
            var panel = GmScreen.CurrentPanel();
            return panel != null ? panel.GetComponentInChildren<UI_TrinketPicker>(true) : null;
        }

        /// <summary>BACK on the setup screen: the settings sub-panel closes first, then the gamemode window.</summary>
        internal static void Back()
        {
            var panel = GmScreen.CurrentPanel();
            if (panel == null || UI_GamemodeScreen.instance == null) { CtLog.Warn("[Lobby] dev: no gamemode screen"); return; }
            if (panel.newGameSettingsPanel != null && panel.newGameSettingsPanel.activeInHierarchy && panel.gamemodeInfoPanel != null)
                panel.CloseSettingsPanel();
            else
                panel.CloseWindow();
        }

        internal static void SetSetting(string id, bool on)
        {
            var panel = GmScreen.CurrentPanel();
            if (panel == null) { CtLog.Warn("[Lobby] dev: no gamemode screen"); return; }
            foreach (var row in panel.GetComponentsInChildren<UI_GamemodeSetting>(true))
            {
                if (row.gamemodeSetting == null || row.gamemodeSetting.id != id) continue;
                if (!row.toggle.interactable) CtLog.Info($"[Lobby] dev: setting '{id}' is read-only here");
                else row.toggle.isOn = on; // fires ToggleSetting like a click
                CtLog.Info($"[Lobby] dev: setting '{id}' now {row.toggle.isOn}");
                return;
            }
            CtLog.Warn($"[Lobby] dev: no setting row '{id}'");
        }

        internal static void ToggleTrinket(string name)
        {
            var picker = Picker();
            if (picker == null) { CtLog.Warn("[Lobby] dev: no trinket picker"); return; }
            foreach (var icon in picker.GetComponentsInChildren<UI_TrinketPicker_Icon>(true))
            {
                var t = icon.trinket;
                if (t == null || (t.name.IndexOf(name, StringComparison.OrdinalIgnoreCase) < 0 && (t.title ?? "").IndexOf(name, StringComparison.OrdinalIgnoreCase) < 0)) continue;
                icon.OnClick();
                CtLog.Info($"[Lobby] dev: clicked {t.name}; selected=[{string.Join(",", picker.selectedTrinkets.ConvertAll(x => x.name))}]");
                return;
            }
            CtLog.Warn($"[Lobby] dev: no trinket icon '{name}'");
        }

        /// <summary>Clicks PLAY (READY on clients).</summary>
        internal static void PressPlay()
        {
            var picker = Picker();
            var b = picker != null ? picker.playButton : null;
            if (b == null) { CtLog.Warn("[Lobby] dev: no play button"); return; }
            if (!b.interactable || !b.gameObject.activeInHierarchy) { CtLog.Info("[Lobby] dev: play button not clickable"); return; }
            b.onClick.Invoke();
        }
    }

    public static class LobbyDebug
    {
        public static string Describe() => GamemodeLobby.Describe();
    }
}
