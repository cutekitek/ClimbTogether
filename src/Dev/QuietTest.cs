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

        /// <summary><c>-ct-fps N</c>: frame cap for test instances (vSync off). The game applies its own settings at start,
        /// so it is re-enforced every frame.</summary>
        public static int Fps;
        /// <summary><c>-ct-res WxH</c>: windowed resolution for test instances. The game's saved resolution (it opened
        /// test windows at 3840x2160) overrides -screen-width/-height, so it is re-enforced (at most every 2 s).</summary>
        public static int ResW, ResH;
        private static float _nextRes;
        private static bool _perfLogged;
        private static int _resApplied;

        public static bool ParseRes(string v)
        {
            if (string.IsNullOrEmpty(v)) return false;
            var p = v.ToLowerInvariant().Split('x');
            if (p.Length != 2 || !int.TryParse(p[0], out int w) || !int.TryParse(p[1], out int h) || w < 320 || h < 200) return false;
            ResW = w; ResH = h;
            return true;
        }

        private static void EnforcePerf()
        {
            if (Fps > 0)
            {
                if (QualitySettings.vSyncCount != 0) QualitySettings.vSyncCount = 0;
                if (Application.targetFrameRate != Fps) Application.targetFrameRate = Fps;
            }
            if (ResW > 0 && Time.unscaledTime >= _nextRes)
            {
                _nextRes = Time.unscaledTime + 2f;
                if (Screen.width != ResW || Screen.height != ResH || Screen.fullScreenMode != FullScreenMode.Windowed)
                {
                    if (_resApplied++ < 5) CtLog.Info($"[Dev] test perf: {Screen.width}x{Screen.height} {Screen.fullScreenMode} -> {ResW}x{ResH} Windowed");
                    Screen.SetResolution(ResW, ResH, FullScreenMode.Windowed);
                }
            }
            if (!_perfLogged && (Fps > 0 || ResW > 0) && Time.unscaledTime > 20f)
            {
                _perfLogged = true;
                CtLog.Info($"[Dev] test perf: target {Application.targetFrameRate} fps (vSync {QualitySettings.vSyncCount}), screen {Screen.width}x{Screen.height} {Screen.fullScreenMode}");
            }
        }

        public static void Tick()
        {
            try { EnforcePerf(); } catch { }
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
