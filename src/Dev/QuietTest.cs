using System;
using UnityEngine;

namespace ClimbTogether.Dev
{
    /// <summary>
    /// <c>-ct-quiet</c> (dev / automated tests): the instance makes no sound and captures no input, so test runs don't
    /// disturb whoever is using the PC. Every frame: AudioListener volume 0, cursor unlocked and visible, Rewired
    /// keyboard/mouse/joysticks disabled, Unity Input System devices disabled. Scripted actions (<c>-ct-do</c>) drive
    /// the game instead.
    /// </summary>
    internal static class QuietTest
    {
        public static bool Enabled;
        private static bool _logged;

        public static void Tick()
        {
            if (!Enabled) return;
            try { AudioListener.volume = 0f; } catch { }
            if (Cursor.lockState != CursorLockMode.None) Cursor.lockState = CursorLockMode.None;
            if (!Cursor.visible) Cursor.visible = true;
            try { DisableRewired(); } catch (Exception e) { if (!_logged) CtLog.Warn("[Dev] quiet: Rewired " + e.Message); _logged = true; }
            try { DisableInputSystem(); } catch (Exception e) { if (!_logged) CtLog.Warn("[Dev] quiet: InputSystem " + e.Message); _logged = true; }
        }

        private static void DisableRewired()
        {
            if (!Rewired.ReInput.isReady) return;
            var c = Rewired.ReInput.controllers;
            if (c == null) return;
            if (c.Keyboard != null && c.Keyboard.enabled) c.Keyboard.enabled = false;
            if (c.Mouse != null && c.Mouse.enabled) c.Mouse.enabled = false;
            foreach (var j in c.Joysticks) if (j != null && j.enabled) j.enabled = false;
        }

        private static void DisableInputSystem()
        {
            foreach (var d in UnityEngine.InputSystem.InputSystem.devices)
                if (d != null && d.enabled) UnityEngine.InputSystem.InputSystem.DisableDevice(d);
        }
    }
}
