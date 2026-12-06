using System;
using UnityEngine;

namespace ClimbTogether.Dev
{
    internal static class QuietTest
    {
        public static bool Enabled;
        private static bool _logged;

        public static int Fps;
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
