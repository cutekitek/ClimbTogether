using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace ClimbTogether.UI
{
    /// <summary>
    /// Adds a "MULTIPLAYER" button to the main menu (<c>MenuManager.menu</c>, a <c>UI_Menu</c>) and the pause menu
    /// (<c>CL_GameManager.gMan.pauseMenu</c>) by cloning one of their existing buttons. No Harmony patches: the menus are
    /// polled each frame and injected once per menu instance. Every step is fail-safe; if an anchor doesn't resolve,
    /// nothing is added and the menu stays reachable through the hotkey.
    ///
    /// Clone hygiene: the template is instantiated under an inactive holder (so no Awake/OnEnable runs on the copy),
    /// every game-assembly MonoBehaviour (UI_MenuButton, UI_PressButtonOnInput, ...) and EventTrigger on the copy is
    /// destroyed, and the Button's persistent onClick listeners are replaced, so the copy can never trigger the
    /// original's action.
    /// </summary>
    internal static class MenuInjector
    {
        public const string CloneName = "ClimbTogether.MultiplayerButton";

        private static int _mainMenuDone;    // instance id of the MenuManager we handled (injected or gave up)
        private static int _pauseMenuDone;   // instance id of the pause menu GameObject we handled
        private static float _nextMainTry;
        private static MenuManager _menuManager;
        private static int _mainTries, _pauseTries;
        private const int MaxTries = 6;

        public static Action<bool> OnClicked; // arg: fromPauseMenu

        public static void Update()
        {
            if (!UiConfig.InjectValue) return;
            float now = Time.unscaledTime;

            // ---- main menu
            if (now >= _nextMainTry && UiInput.InMainMenu())
            {
                _nextMainTry = now + 0.5f;
                if (_menuManager == null) _menuManager = UnityEngine.Object.FindAnyObjectByType<MenuManager>();
                if (_menuManager != null && _menuManager.GetInstanceID() != _mainMenuDone && _menuManager.menu != null
                    && _menuManager.menu.gameObject.activeInHierarchy)
                {
                    if (TryInject(_menuManager.menu.gameObject, false, "main menu", ++_mainTries >= MaxTries) || _mainTries >= MaxTries)
                    { _mainMenuDone = _menuManager.GetInstanceID(); _mainTries = 0; }
                }
            }

            // ---- pause menu (only inspected while it is open)
            GameObject pause = null;
            try { pause = CL_GameManager.gMan != null ? CL_GameManager.gMan.pauseMenu : null; } catch { }
            if (pause != null && pause.activeInHierarchy && pause.GetInstanceID() != _pauseMenuDone)
            {
                if (TryInject(pause, true, "pause menu", ++_pauseTries >= MaxTries) || _pauseTries >= MaxTries)
                { _pauseMenuDone = pause.GetInstanceID(); _pauseTries = 0; }
            }
        }

        public static void OnSceneLoaded()
        {
            _menuManager = null;
            _nextMainTry = 0f;
        }

        /// <summary>True when the button exists afterwards. Logs only on the last attempt.</summary>
        private static bool TryInject(GameObject root, bool fromPause, string what, bool lastTry)
        {
            try
            {
                if (root.GetComponentsInChildren<Transform>(true).Any(t => t.name == CloneName)) return true;
                var template = PickTemplate(root);
                if (template == null)
                {
                    if (lastTry) CtLog.Warn($"[UI] {what}: no button to clone; use {CtConfig.MenuKey?.Value} to open the multiplayer menu");
                    return false;
                }
                var clone = CloneButton(template, fromPause);
                CtLog.Info($"[UI] Multiplayer button added to the {what} (template '{template.name}' under '{clone.transform.parent.name}')");
                return true;
            }
            catch (Exception e)
            {
                CtLog.Warn($"[UI] Could not add the multiplayer button to the {what}: {e.Message}");
                return false;
            }
        }

        /// <summary>The group (parent) with the most active, interactable buttons wins; its last button is the template.</summary>
        private static Button PickTemplate(GameObject root)
        {
            var buttons = root.GetComponentsInChildren<Button>(false)
                .Where(b => b != null && b.gameObject.activeInHierarchy && b.interactable && b.transform.parent != null && HasLabel(b))
                .ToList();
            if (buttons.Count == 0) return null;
            var group = buttons.GroupBy(b => b.transform.parent)
                .OrderByDescending(g => g.Count())
                .ThenByDescending(g => g.Key.GetComponent<LayoutGroup>() != null ? 1 : 0)
                .First();
            return group.OrderBy(b => b.transform.GetSiblingIndex()).Last();
        }

        private static bool HasLabel(Button b) =>
            b.GetComponentInChildren<TMPro.TMP_Text>(true) != null || b.GetComponentInChildren<Text>(true) != null;

        private static GameObject CloneButton(Button template, bool fromPause)
        {
            var parent = template.transform.parent;
            var holder = new GameObject("ClimbTogether.CloneHolder");
            holder.SetActive(false);
            GameObject clone;
            try
            {
                clone = UnityEngine.Object.Instantiate(template.gameObject, holder.transform, false);
                clone.name = CloneName;
                StripGameBehaviours(clone);

                var btn = clone.GetComponent<Button>();
                btn.onClick = new Button.ButtonClickedEvent();
                btn.onClick.AddListener(() =>
                {
                    try { OnClicked?.Invoke(fromPause); } catch (Exception e) { CtLog.Error("[UI] menu button", e); }
                });
                SetLabel(clone, template);

                clone.transform.SetParent(parent, false);
                int idx = template.transform.GetSiblingIndex();
                // In a layout group: insert just before the last button (usually Quit/Exit). Otherwise place below it.
                if (parent.GetComponent<LayoutGroup>() != null)
                {
                    clone.transform.SetSiblingIndex(idx);
                }
                else
                {
                    clone.transform.SetSiblingIndex(idx + 1);
                    OffsetBelow(clone.GetComponent<RectTransform>(), template.GetComponent<RectTransform>(), parent);
                }
                clone.SetActive(true);
            }
            finally
            {
                UnityEngine.Object.Destroy(holder);
            }
            return clone;
        }

        private static void StripGameBehaviours(GameObject clone)
        {
            var gameAsm = typeof(MenuManager).Assembly;
            foreach (var mb in clone.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (mb == null) continue;
                var t = mb.GetType();
                if (t.Assembly == gameAsm || mb is EventTrigger) UnityEngine.Object.DestroyImmediate(mb);
            }
        }

        private static void SetLabel(GameObject clone, Button template)
        {
            string original = null;
            var tmp = clone.GetComponentInChildren<TMPro.TMP_Text>(true);
            if (tmp != null) original = tmp.text;
            var txt = tmp == null ? clone.GetComponentInChildren<Text>(true) : null;
            if (txt != null) original = txt.text;
            bool upper = !string.IsNullOrEmpty(original) && original == original.ToUpperInvariant();
            string label = upper ? "MULTIPLAYER" : "Multiplayer";
            if (tmp != null) tmp.text = label;
            if (txt != null) txt.text = label;
        }

        private static void OffsetBelow(RectTransform clone, RectTransform template, Transform parent)
        {
            if (clone == null || template == null) return;
            // Use the spacing between the template and the closest button above it, else its own height + 8.
            float step = template.rect.height + 8f;
            var siblings = new List<RectTransform>();
            foreach (Transform c in parent) if (c != clone && c != template && c.GetComponent<Button>() != null && c is RectTransform rt) siblings.Add(rt);
            var above = siblings.Where(s => s.anchoredPosition.y > template.anchoredPosition.y)
                .OrderBy(s => s.anchoredPosition.y).FirstOrDefault();
            if (above != null) step = above.anchoredPosition.y - template.anchoredPosition.y;
            clone.anchoredPosition = template.anchoredPosition - new Vector2(0f, step);
        }
    }
}
