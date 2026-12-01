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
            // Only while the pause menu's main page (with RESUME) is showing: with the Settings page open, the group with
            // the most buttons is the settings tab row, and the button ended up there (pushing GAMEPLAY under SAVE AND CLOSE).
            if (pause != null && pause.activeInHierarchy && pause.GetInstanceID() != _pauseMenuDone && ResumeVisible(pause))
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
                var template = PickTemplate(root, fromPause);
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

        /// <summary>The group (parent) with the most active, interactable buttons wins; its last button is the template.
        /// In the pause menu only the RESUME button's own group is considered (never the Settings page's tab rows).</summary>
        private static Button PickTemplate(GameObject root, bool fromPause)
        {
            Transform only = null;
            if (fromPause)
            {
                var resume = FindResume(root);
                if (resume == null || resume.transform.parent == null) return null;
                only = resume.transform.parent;
            }
            var buttons = root.GetComponentsInChildren<Button>(false)
                .Where(b => b != null && b.gameObject.activeInHierarchy && b.interactable && b.transform.parent != null && HasLabel(b)
                            && (only == null || b.transform.parent == only))
                .ToList();
            if (buttons.Count == 0) return null;
            var group = buttons.GroupBy(b => b.transform.parent)
                .OrderByDescending(g => g.Count())
                .ThenByDescending(g => g.Key.GetComponent<LayoutGroup>() != null ? 1 : 0)
                .First();
            return group.OrderBy(b => b.transform.GetSiblingIndex()).Last();
        }

        private static bool ResumeVisible(GameObject root) => FindResume(root) != null;

        /// <summary>The pause menu's RESUME button while its page is usable. The pages are switched with CanvasGroups, not
        /// SetActive, so <see cref="Selectable.IsInteractable"/> (which honours CanvasGroup.interactable) is what tells
        /// the main page from the Settings page.</summary>
        private static Button FindResume(GameObject root)
        {
            try
            {
                foreach (var b in root.GetComponentsInChildren<Button>(false))
                {
                    if (b == null || !b.gameObject.activeInHierarchy || !b.IsInteractable()) continue;
                    var tmp = b.GetComponentInChildren<TMPro.TMP_Text>(false);
                    string t = tmp != null ? tmp.text : b.GetComponentInChildren<Text>(false)?.text;
                    if (t != null && string.Equals(t.Trim(), "Resume", StringComparison.OrdinalIgnoreCase)) return b;
                }
            }
            catch { }
            return null;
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
                try { FitLabel(clone, parent); } catch (Exception e) { CtLog.Warn("[UI] menu label fit: " + e.Message); }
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

        /// <summary>
        /// "MULTIPLAYER" is longer than the template's label (usually QUIT): give the button the width of the widest
        /// sibling button, keep the label on one line and let it shrink (never grow) to fit that width, so it doesn't
        /// wrap onto two lines and overlap the buttons around it.
        /// </summary>
        private static void FitLabel(GameObject clone, Transform parent)
        {
            var rt = clone.GetComponent<RectTransform>();
            if (rt != null)
            {
                float widest = rt.rect.width;
                foreach (Transform c in parent)
                    if (c != clone.transform && c.gameObject.activeInHierarchy && c.GetComponent<Button>() != null && c is RectTransform s)
                        widest = Mathf.Max(widest, s.rect.width);
                if (widest > rt.rect.width + 0.5f) rt.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, widest);
                var le = clone.GetComponent<LayoutElement>();
                if (le != null && le.preferredWidth > 0f && le.preferredWidth < widest) le.preferredWidth = widest;
            }
            foreach (var tmp in clone.GetComponentsInChildren<TMPro.TMP_Text>(true))
            {
                var fitter = tmp.GetComponent<ContentSizeFitter>();
                if (fitter != null) fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
                var lrt = tmp.rectTransform;
                if (rt != null && lrt != rt && lrt.anchorMin.x == lrt.anchorMax.x && lrt.rect.width < rt.rect.width)
                    lrt.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, rt.rect.width);
                float size = tmp.fontSize;
                tmp.textWrappingMode = TMPro.TextWrappingModes.NoWrap;
                tmp.overflowMode = TMPro.TextOverflowModes.Overflow;
                tmp.enableAutoSizing = true;
                tmp.fontSizeMax = size;
                tmp.fontSizeMin = Mathf.Max(1f, size * 0.35f);
                tmp.ForceMeshUpdate();
                CtLog.Info($"[UI] menu label: button {rt?.rect.width:0}x{rt?.rect.height:0}, label {lrt.rect.width:0}, font {size:0} -> {tmp.fontSize:0}");
            }
            foreach (var txt in clone.GetComponentsInChildren<Text>(true))
            {
                int size = txt.fontSize;
                txt.horizontalOverflow = HorizontalWrapMode.Wrap;
                txt.verticalOverflow = VerticalWrapMode.Truncate;
                txt.resizeTextForBestFit = true;
                txt.resizeTextMaxSize = size;
                txt.resizeTextMinSize = Mathf.Max(1, Mathf.RoundToInt(size * 0.35f));
            }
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
