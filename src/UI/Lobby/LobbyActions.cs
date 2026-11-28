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

    /// <summary>
    /// Dev "uiclick": a real pointer click through the EventSystem (raycast at the control's screen position, then
    /// pointer down / up / click on whatever the raycast hits), so CanvasGroups, raycast blockers and interactable
    /// states are honoured exactly as for a mouse click. Targets: "play" (PLAY / READY), "back", "trinket NAME".
    /// </summary>
    internal static class UiClicks
    {
        internal static string Click(string target)
        {
            var picker = LobbyActions.Picker();
            if (picker == null) return "no trinket picker";
            RectTransform rt = null;
            target = (target ?? "").Trim();
            if (target.Equals("play", StringComparison.OrdinalIgnoreCase)) rt = picker.playButton != null ? picker.playButton.transform as RectTransform : null;
            else if (target.Equals("back", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var b in GmScreen.CurrentPanel().newGameSettingsPanel.GetComponentsInChildren<UnityEngine.UI.Button>(true))
                    if (b.gameObject.activeInHierarchy && b.GetComponentInChildren<TMPro.TMP_Text>(true) is TMPro.TMP_Text tx && tx.text.Trim().Equals("BACK", StringComparison.OrdinalIgnoreCase)) { rt = b.transform as RectTransform; break; }
            }
            else if (target.StartsWith("trinket ", StringComparison.OrdinalIgnoreCase))
            {
                string name = target.Substring(8).Trim();
                foreach (var icon in picker.GetComponentsInChildren<UI_TrinketPicker_Icon>(true))
                    if (icon.trinket != null && icon.gameObject.activeInHierarchy && (icon.trinket.name.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0 || (icon.trinket.title ?? "").IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0))
                    { rt = icon.transform as RectTransform; break; }
            }
            if (rt == null) return "target not found: " + target;

            var es = UnityEngine.EventSystems.EventSystem.current;
            if (es == null) return "no EventSystem";
            var canvas = rt.GetComponentInParent<Canvas>();
            var cam = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
            Vector2 pos = RectTransformUtility.WorldToScreenPoint(cam, rt.TransformPoint(rt.rect.center));
            var data = new UnityEngine.EventSystems.PointerEventData(es) { position = pos, button = UnityEngine.EventSystems.PointerEventData.InputButton.Left };
            var hits = new System.Collections.Generic.List<UnityEngine.EventSystems.RaycastResult>();
            es.RaycastAll(data, hits);
            string blocked = GmScreen.BlockingGroups(rt);
            if (hits.Count == 0) return $"{target}: raycast at {pos} hit nothing; blocking groups:{blocked}";
            var hit = hits[0];
            data.pointerCurrentRaycast = hit; data.pointerPressRaycast = hit;
            var go = hit.gameObject;
            var down = UnityEngine.EventSystems.ExecuteEvents.ExecuteHierarchy(go, data, UnityEngine.EventSystems.ExecuteEvents.pointerDownHandler);
            var clickTarget = UnityEngine.EventSystems.ExecuteEvents.GetEventHandler<UnityEngine.EventSystems.IPointerClickHandler>(go);
            data.pointerPress = down ?? clickTarget; data.rawPointerPress = go;
            UnityEngine.EventSystems.ExecuteEvents.Execute(data.pointerPress, data, UnityEngine.EventSystems.ExecuteEvents.pointerUpHandler);
            bool clicked = clickTarget != null && UnityEngine.EventSystems.ExecuteEvents.Execute(clickTarget, data, UnityEngine.EventSystems.ExecuteEvents.pointerClickHandler);
            bool onTarget = clickTarget != null && (clickTarget.transform == rt || clickTarget.transform.IsChildOf(rt) || rt.IsChildOf(clickTarget.transform));
            var sel = clickTarget != null ? clickTarget.GetComponent<UnityEngine.UI.Selectable>() : null;
            string selState = sel != null ? $" interactable={sel.interactable} isInteractable={sel.IsInteractable()}" : "";
            return $"{target}: hit '{go.name}' click handler '{(clickTarget != null ? clickTarget.name : "none")}' onTarget={onTarget} clicked={clicked}{selState}; blocking groups:{(blocked.Length == 0 ? " none" : blocked)}; selected=[{string.Join(",", picker.selectedTrinkets.ConvertAll(x => x.name))}]";
        }
    }

    public static class LobbyDebug
    {
        public static string Describe() => GamemodeLobby.Describe();
    }
}
