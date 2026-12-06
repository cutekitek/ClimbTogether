using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.EventSystems;

namespace ClimbTogether.UI
{
    internal static class UiInput
    {
        private static bool _menuWantsCursor;
        private static bool _chatTyping;
        private static int _releaseFrame = -1;

        private static bool _cursorTaken;
        private static bool _savedShowCursor;
        private static CursorLockMode _savedLock;
        private static bool _savedVisible;
        private static bool _savedPaused;
        private static readonly List<BaseInputModule> _disabledModules = new List<BaseInputModule>();
        private static EventSystem _blockedEventSystem;

        internal static readonly Dictionary<string, bool> FrozenPressed = new Dictionary<string, bool>();
        internal static bool FreezeSnapshotPending;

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

        public static void Tick()
        {
            if (!_menuWantsCursor) return;
            if (Cursor.lockState != CursorLockMode.None) Cursor.lockState = CursorLockMode.None;
            if (!Cursor.visible) Cursor.visible = true;
            try { if (!CL_GameManager.showCursor) CL_GameManager.showCursor = true; } catch { }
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

        public static bool GameTextInputActive()
        {
            try { return CommandConsole.IsConsoleVisible() || OS_Manager.inUse; } catch { return false; }
        }
    }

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
