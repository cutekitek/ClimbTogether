using System.Collections.Generic;
using System.Linq;
using ClimbTogether.Networking;
using HarmonyLib;

namespace ClimbTogether.UI.Lobby
{

    [HarmonyPatch(typeof(UI_GamemodeScreen_Panel), nameof(UI_GamemodeScreen_Panel.LoadGamemode))]
    internal static class Patch_GamemodePanel_LoadGamemode
    {
        private static bool Prefix()
        {
            if (!Net.Active) return true;
            if (Net.IsClient) { LobbyClient.ToggleReady(); return false; }
            if (!LobbyHost.AllowPlay()) return false;
            Game.World.ProgressionGuards.MenuChoicesSave = true;
            return true;
        }

        private static void Finalizer() => Game.World.ProgressionGuards.MenuChoicesSave = false;
    }

    [HarmonyPatch(typeof(UI_GamemodeScreen), nameof(UI_GamemodeScreen.LoadGamemode))]
    internal static class Patch_GamemodeScreen_LoadGamemode
    {
        private static bool Prefix()
        {
            if (!Net.IsClient) return true;
            CtLog.Info("[Lobby] client gamemode load blocked (the host starts runs)");
            Toasts.Show("The host starts the run");
            return false;
        }
    }

    [HarmonyPatch(typeof(UI_GamemodeScreen), nameof(UI_GamemodeScreen.LoadGamemodeSave))]
    internal static class Patch_GamemodeScreen_LoadGamemodeSave
    {
        private static bool Prefix()
        {
            if (!Net.IsClient) return true;
            Toasts.Show("Saved runs can't be continued in a session");
            return false;
        }
    }

    [HarmonyPatch(typeof(UI_GamemodeScreen), nameof(UI_GamemodeScreen.DeleteGamemodeSave))]
    internal static class Patch_GamemodeScreen_DeleteGamemodeSave
    {
        private static bool Prefix() => !Net.IsClient;
    }

    [HarmonyPatch(typeof(UI_GamemodeScreen_Panel), nameof(UI_GamemodeScreen_Panel.StartNewGame))]
    internal static class Patch_GamemodePanel_StartNewGame
    {
        private static bool Prefix(UI_GamemodeScreen_Panel __instance)
        {
            if (!Net.IsClient) return true;
            return LobbyClient.AllowStartNewGame(__instance.GetGamemode());
        }
    }

    [HarmonyPatch(typeof(UI_GamemodeScreen_Panel), nameof(UI_GamemodeScreen_Panel.CloseSettingsPanel))]
    internal static class Patch_GamemodePanel_CloseSettingsPanel
    {
        private static void Postfix(UI_GamemodeScreen_Panel __instance)
        {
            if (Net.IsClient && LobbyClient.Governs(__instance.GetGamemode())) LobbyClient.OnUserLeft("back");
        }
    }

    [HarmonyPatch(typeof(UI_GamemodeScreen), nameof(UI_GamemodeScreen.CloseWindow))]
    internal static class Patch_GamemodeScreen_CloseWindow
    {
        private static void Postfix()
        {
            if (Net.IsClient && LobbyClient.Governs(GmScreen.CurrentMode())) LobbyClient.OnUserLeft("closed the gamemode window");
        }
    }

    [HarmonyPatch(typeof(UI_GamemodeScreen), nameof(UI_GamemodeScreen.Initialize))]
    internal static class Patch_GamemodeScreen_Initialize
    {
        private static void Prefix(M_Gamemode mode)
        {
            if (Net.IsClient && !LobbyClient.Programmatic && LobbyClient.Remote != null && mode != null && mode.name != LobbyClient.Remote.ModeAsset)
                LobbyClient.OnUserLeft("opened " + mode.name);
        }
    }


    internal static class SettingRows
    {
        internal static readonly AccessTools.FieldRef<UI_GamemodeSetting, UI_GamemodeScreen_Panel> Panel =
            AccessTools.FieldRefAccess<UI_GamemodeSetting, UI_GamemodeScreen_Panel>("gamemodePanel");
        private static float _nextToast;
        private static readonly HashSet<UI_GamemodeSetting> _locked = new HashSet<UI_GamemodeSetting>();
        private static readonly System.Reflection.MethodInfo UpdateColor = AccessTools.Method(typeof(UI_GamemodeSetting), "UpdateColor");

        internal static void Lock(UI_GamemodeSetting row)
        {
            row.toggle.interactable = false;
            _locked.Add(row);
        }

        internal static void Unlock()
        {
            if (_locked.Count == 0) return;
            foreach (var row in _locked)
            {
                if (row == null) continue;
                try { UpdateColor?.Invoke(row, null); }
                catch (System.Exception e) { CtLog.Debug("[Lobby] setting row restore: " + e.Message); if (row.toggle != null) row.toggle.interactable = true; }
            }
            _locked.Clear();
        }

        internal static bool Governed(UI_GamemodeSetting row)
        {
            if (!Net.IsClient || row == null) return false;
            var p = Panel(row);
            return p != null && LobbyClient.Governs(p.GetGamemode());
        }

        internal static void Toast()
        {
            if (UnityEngine.Time.unscaledTime < _nextToast) return;
            _nextToast = UnityEngine.Time.unscaledTime + 2f;
            Toasts.Show("Settings are chosen by the host");
        }
    }

    [HarmonyPatch(typeof(UI_GamemodeSetting), nameof(UI_GamemodeSetting.ToggleSetting))]
    internal static class Patch_GamemodeSetting_ToggleSetting
    {
        private static bool Prefix(UI_GamemodeSetting __instance, bool b)
        {
            if (LobbyClient.Programmatic || !SettingRows.Governed(__instance)) return true;
            __instance.toggle.SetIsOnWithoutNotify(!b);
            SettingRows.Toast();
            return false;
        }
    }

    [HarmonyPatch(typeof(UI_GamemodeSetting), "UpdateColor")]
    internal static class Patch_GamemodeSetting_UpdateColor
    {
        private static void Postfix(UI_GamemodeSetting __instance)
        {
            if (SettingRows.Governed(__instance) && __instance.toggle != null) SettingRows.Lock(__instance);
        }
    }


    internal static class PickerRules
    {
        internal static M_Gamemode Mode(UI_TrinketPicker p) => p != null && p.parentPanel != null ? p.parentPanel.GetGamemode() : null;

        internal static void ApplyHostOnly(UI_TrinketPicker picker)
        {
            var remote = LobbyClient.Remote;
            if (remote == null) return;
            picker.selectedTrinkets.RemoveAll(t => t != null && LoadoutRules.IsHostOnly(t));
            foreach (var icon in picker.trinketIcons)
            {
                if (icon == null || icon.trinket == null) continue;
                if (LoadoutRules.IsHostOnly(icon.trinket) && remote.HostOnly.Contains(icon.trinket.name) && !picker.selectedTrinkets.Contains(icon.trinket))
                    picker.selectedTrinkets.Add(icon.trinket);
            }
            GmScreen.RefreshPickerActivation(picker);
        }
    }

    [HarmonyPatch(typeof(UI_TrinketPicker), nameof(UI_TrinketPicker.ReloadTrinkets))]
    internal static class Patch_TrinketPicker_ReloadTrinkets
    {
        private static void Postfix(UI_TrinketPicker __instance)
        {
            if (Net.IsClient && LobbyClient.Governs(PickerRules.Mode(__instance))) PickerRules.ApplyHostOnly(__instance);
        }
    }

    [HarmonyPatch(typeof(UI_TrinketPicker), nameof(UI_TrinketPicker.SelectTrinket))]
    internal static class Patch_TrinketPicker_SelectTrinket
    {
        private static bool Prefix(UI_TrinketPicker __instance, Trinket t)
        {
            if (!Net.IsClient || !LobbyClient.Governs(PickerRules.Mode(__instance)) || !LoadoutRules.IsHostOnly(t)) return true;
            __instance.ShowTrinketDescription(t);
            SettingRows.Toast();
            return false;
        }

        private static void Postfix(UI_TrinketPicker __instance)
        {
            if (Net.IsClient && LobbyClient.Governs(PickerRules.Mode(__instance))) LobbyClient.LoadoutChanged();
        }
    }

    [HarmonyPatch(typeof(StatManager.SaveData), nameof(StatManager.SaveData.SetGamemodeTrinkets))]
    internal static class Patch_SaveData_SetGamemodeTrinkets
    {
        private static void Prefix(StatManager.SaveData __instance, string __0, ref List<string> __1)
        {
            if (!Net.IsClient || LobbyClient.Remote == null || __1 == null) return;
            var old = __instance.GetGamemodeTrinkets(__0) ?? new List<string>();
            var list = __1.Where(n => !Loadouts.IsHostOnly(n)).ToList();
            foreach (var n in old) if (Loadouts.IsHostOnly(n) && !list.Contains(n)) list.Add(n);
            __1 = list;
        }
    }

    [HarmonyPatch(typeof(UI_TrinketPicker), nameof(UI_TrinketPicker.ShowTrinketDescription))]
    internal static class Patch_TrinketPicker_ShowTrinketDescription
    {
        private static void Postfix(UI_TrinketPicker __instance, Trinket t)
        {
            if (!Net.Active || Net.Peers.Count < 2 || t == null || !t.isBinding || __instance.descriptionText == null) return;
            var rule = LoadoutRules.Classify(t);
            string note = rule.HostOnly
                ? (Net.IsClient ? "HOST'S CHOICE, applies to every player: " : "Applies to every player: ") + rule.Reason
                : "Per player: only affects whoever picks it";
            __instance.descriptionText.text += $"\n<size=85%><color=#FF9E00>{note}</color></size>";
        }
    }


    [HarmonyPatch(typeof(M_Gamemode), nameof(M_Gamemode.StartFreshGamemode))]
    internal static class Patch_M_Gamemode_StartFreshGamemode
    {
        private static void Prefix(M_Gamemode __instance)
        {
            if (!Net.IsClient) return;
            LobbyClient.InFreshStart = true;
            LobbyClient.FreshMode = __instance;
        }
        private static void Finalizer() => LobbyClient.InFreshStart = false;
    }

    [HarmonyPatch(typeof(StatManager.SaveData), nameof(StatManager.SaveData.GetGamemodeTrinkets))]
    internal static class Patch_SaveData_GetGamemodeTrinkets
    {
        private static void Postfix(ref List<string> __result)
        {
            if (!LobbyClient.InFreshStart || !Net.IsClient) return;
            LobbyClient.InFreshStart = false;
            __result = LobbyClient.EffectiveLoadout(__result, LobbyClient.FreshMode);
        }
    }
}
