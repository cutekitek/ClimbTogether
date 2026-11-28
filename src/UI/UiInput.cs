using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.EventSystems;

namespace ClimbTogether.UI
{
    /// <summary>
    /// Input/cursor ownership for the mod's UI.
    /// <list type="bullet">
    /// <item><b>Keyboard/game input</b>: while <see cref="Capturing"/> is true, <see cref="InputBlockPatch"/> zeroes the game's
    ///   per-frame input snapshot (InputManager.UpdateInputs postfix), so typing does not move, jump or pause the game.
    ///   Grip buttons keep the state they had when capture began, so opening the menu never drops you off a wall.
    ///   Capture lingers for two frames after release so the closing key (Escape/Enter) is not seen by the game.</item>
    /// <item><b>Cursor</b> (<see cref="WantCursor"/>): the menu shows and unlocks the cursor through the game's own
    ///   <c>CL_GameManager.showCursor</c> property and restores the previous state afterwards.</item>
    /// <item><b>uGUI clicks</b>: while the cursor is ours, the scene EventSystem's input modules are disabled so clicks on
    ///   the IMGUI window don't also press the game's menu buttons underneath; they are re-enabled on release. The
    ///   EventSystem itself stays enabled: the game's menu scripts read <c>EventSystem.current</c> every frame and throw
    ///   when it is null.</item>
    /// </list>
    /// No state is touched while nothing is open, so the game is unaffected when the UI is closed.
    /// </summary>
    internal static class UiInput
    {
        private static bool _menuWantsCursor;
        private static bool _chatTyping;
        private static int _releaseFrame = -1;

        // Cursor state saved when the menu took over.
        private static bool _cursorTaken;
        private static bool _savedShowCursor;
        private static CursorLockMode _savedLock;
        private static bool _savedVisible;
        private static bool _savedPaused;
        private static readonly List<BaseInputModule> _disabledModules = new List<BaseInputModule>();
        private static EventSystem _blockedEventSystem;

        /// <summary>Grip buttons whose Pressed state is frozen during capture.</summary>
        internal static readonly Dictionary<string, bool> FrozenPressed = new Dictionary<string, bool>();
        internal static bool FreezeSnapshotPending;

        /// <summary>True while the UI owns the keyboard (plus a 2-frame tail after release).</summary>
        public static bool Capturing => _menuWantsCursor || _chatTyping || Time.frameCount <= _releaseFrame;

        public static bool WantCursor => _menuWantsCursor;

        public static void SetMenuOpen(bool open)
        {
            if (open == _menuWantsCursor) return;
            bool wasCapturing = _menuWantsCursor || _chatTyping;
            _menuWantsCursor = open;
            if (open) TakeCursor(); else RestoreCursor();
            OnCaptureChanged(wasCapturing);
        }

        public static void SetChatTyping(bool typing)
        {
            if (typing == _chatTyping) return;
            bool wasCapturing = _menuWantsCursor || _chatTyping;
            _chatTyping = typing;
            OnCaptureChanged(wasCapturing);
        }

        private static void OnCaptureChanged(bool wasCapturing)
        {
            bool now = _menuWantsCursor || _chatTyping;
            if (now && !wasCapturing && Time.frameCount > _releaseFrame) { FrozenPressed.Clear(); FreezeSnapshotPending = true; }
            if (!now && wasCapturing) _releaseFrame = Time.frameCount + 2;
        }

        /// <summary>Called every frame by the UI module: keeps the cursor free while the menu is open.</summary>
        public static void Tick()
        {
            if (!_menuWantsCursor) return;
            if (Cursor.lockState != CursorLockMode.None) Cursor.lockState = CursorLockMode.None;
            if (!Cursor.visible) Cursor.visible = true;
            try { if (!CL_GameManager.showCursor) CL_GameManager.showCursor = true; } catch { }
            // A scene change may bring a new EventSystem; keep uGUI input off while our window is up.
            var es = EventSystem.current;
            if (es != null && es != _blockedEventSystem)
            {
                RestoreEventSystem();
                _blockedEventSystem = es;
                foreach (var m in es.GetComponents<BaseInputModule>())
                    if (m != null && m.enabled) { m.enabled = false; _disabledModules.Add(m); }
            }
        }

        private static void TakeCursor()
        {
            if (_cursorTaken) return;
            _cursorTaken = true;
            _savedLock = Cursor.lockState;
            _savedVisible = Cursor.visible;
            try { _savedShowCursor = CL_GameManager.showCursor; } catch { _savedShowCursor = true; }
            _savedPaused = IsGamePaused();
            Tick();
        }

        private static void RestoreCursor()
        {
            RestoreEventSystem();
            if (!_cursorTaken) return;
            _cursorTaken = false;
            // If the game changed its pause state while we were open, its own Pause/UnPause decided the cursor:
            // derive from the current state instead of restoring a stale one.
            bool paused = IsGamePaused();
            bool show = paused == _savedPaused ? _savedShowCursor : paused;
            CursorLockMode lockMode = paused == _savedPaused ? _savedLock : (paused ? CursorLockMode.None : CursorLockMode.Locked);
            if (InMainMenu()) { show = true; lockMode = CursorLockMode.None; }
            try { CL_GameManager.showCursor = show; } catch { }
            Cursor.lockState = lockMode;
            Cursor.visible = paused == _savedPaused ? _savedVisible && show : show;
        }

        private static void RestoreEventSystem()
        {
            foreach (var m in _disabledModules) if (m != null) m.enabled = true;
            _disabledModules.Clear();
            _blockedEventSystem = null;
        }

        public static bool IsGamePaused()
        {
            try { return CL_GameManager.gMan != null && CL_GameManager.gMan.isPaused; } catch { return false; }
        }

        public static bool InMainMenu()
        {
            var s = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;
            return s != null && s.IndexOf("Menu", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>The game's own text consumers are open (console, in-world computer): hotkeys must stay quiet.</summary>
        public static bool GameTextInputActive()
        {
            try { return CommandConsole.IsConsoleVisible() || OS_Manager.inUse; } catch { return false; }
        }
    }

    /// <summary>
    /// UI-owned input gate (documented in docs: WS-H patches InputManager.UpdateInputs, which no other workstream owns).
    /// Postfix only; returns immediately unless the mod's menu or chat input is open.
    /// </summary>
    [HarmonyPatch(typeof(InputManager), nameof(InputManager.UpdateInputs))]
    internal static class InputBlockPatch
    {
        private static readonly AccessTools.FieldRef<InputManager, List<InputManager.ButtonInput>> ButtonsRef =
            AccessTools.FieldRefAccess<InputManager, List<InputManager.ButtonInput>>("buttonInputs");
        private static readonly AccessTools.FieldRef<InputManager, List<InputManager.VectorInput>> VectorsRef =
            AccessTools.FieldRefAccess<InputManager, List<InputManager.VectorInput>>("vectorInputs");

        private static bool IsGrip(string name) => name == "Hand-Left" || name == "Hand-Right";

        private static void Postfix(InputManager __instance)
        {
            if (!UiInput.Capturing || __instance == null) return;
            var buttons = ButtonsRef(__instance);
            if (buttons != null)
            {
                if (UiInput.FreezeSnapshotPending)
                {
                    UiInput.FreezeSnapshotPending = false;
                    foreach (var b in buttons)
                        if (b != null && b.name != null && IsGrip(b.name)) UiInput.FrozenPressed[b.name] = b.Pressed;
                }
                foreach (var b in buttons)
                {
                    if (b == null) continue;
                    b.Down = false;
                    b.Up = false;
                    b.Pressed = b.name != null && UiInput.FrozenPressed.TryGetValue(b.name, out bool held) && held;
                }
            }
            var vectors = VectorsRef(__instance);
            if (vectors != null)
            {
                foreach (var v in vectors)
                {
                    if (v == null) continue;
                    v.vector = Vector2.zero;
                    v.axis = 0f;
                    v.Pressed = false; v.Down = false; v.Up = false;
                }
            }
        }
    }
}
