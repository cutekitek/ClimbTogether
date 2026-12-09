using System;
using System.Text;
using ClimbTogether.Networking;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ClimbTogether.UI.Voice
{
    internal static partial class VoiceSettingsPage
    {
        private static string _pendingTab;
        private static float _pendingUntil;

        static partial void DevTick(float now)
        {
            if (_pendingTab != null) TryPendingTab(now);
        }

        private static Page FirstVisible()
        {
            foreach (var p in _pages) if (p.Tab != null && p.WasVisible) return p;
            return null;
        }

        internal static string Open(string tab)
        {
            string how;
            var gm = CL_GameManager.gMan;
            GameObject pause = gm != null ? gm.pauseMenu : null;
            if (pause != null)
            {
                if (!pause.activeInHierarchy) gm.Pause();
                var b = VoiceUi.FindPauseButton(pause, "settings");
                if (b == null) return "pause menu has no SETTINGS button";
                b.onClick.Invoke();
                how = "pause menu SETTINGS";
            }
            else
            {
                var b = FindButtonByLabel("settings");
                if (b == null) return "no SETTINGS button";
                b.onClick.Invoke();
                how = "main menu " + PathOf(b.transform);
            }
            _pendingTab = string.IsNullOrEmpty(tab) ? "audio" : tab;
            _pendingUntil = Time.unscaledTime + 5f;
            return "pressed " + how + "; selecting tab '" + _pendingTab + "'";
        }

        internal static string SelectTab(string tab)
        {
            _pendingTab = tab; _pendingUntil = Time.unscaledTime + 5f;
            TryPendingTab(Time.unscaledTime);
            return _pendingTab == null ? "selected " + tab : "pending " + tab;
        }

        private static void TryPendingTab(float now)
        {
            if (now > _pendingUntil) { CtLog.Warn("[Voice] settings: tab '" + _pendingTab + "' never became selectable"); _pendingTab = null; return; }
            foreach (var tg in UnityEngine.Object.FindObjectsByType<UI_TabGroup>(FindObjectsSortMode.None))
            {
                if (tg == null || !tg.isActiveAndEnabled || tg.tabs == null || !Visible(tg.transform)) continue;
                bool hasVa = false, hasTab = false;
                foreach (var t in tg.tabs) { if (t?.name == "videoaudio") hasVa = true; if (t?.name == _pendingTab) hasTab = true; }
                if (hasVa) tg.SelectTab("videoaudio", true);
                if (!hasTab) continue;
                tg.SelectTab(_pendingTab, true);
                CtLog.Info($"[Voice] settings: selected tab '{_pendingTab}' of {PathOf(tg.transform)}");
                _pendingTab = null;
                return;
            }
        }

        internal static string SetTest(bool on)
        {
            var p = FirstVisible();
            if (p == null || p.Test == null) { _testOn = on && PageVisible; return "no visible audio page (test " + _testOn + ")"; }
            if (!p.Test.interactable) return "test toggle not interactable (mic live in the session)";
            p.Test.isOn = on;
            return "mic test " + (_testOn ? "on" : "off");
        }

        internal static string SetLoop(bool on)
        {
            var p = FirstVisible();
            if (p?.Loop != null) p.Loop.isOn = on; else if (VoiceConfig.TestLoopback != null) VoiceConfig.TestLoopback.Value = on;
            return "hear myself " + VoiceConfig.TestLoopbackValue;
        }

        internal static string SetGain(float g)
        {
            var p = FirstVisible();
            if (p?.Gain != null) p.Gain.value = g; else if (VoiceConfig.MicGain != null) VoiceConfig.MicGain.Value = VoiceMicGain.Snap(g);
            return $"mic gain {VoiceConfig.MicGainValue:0.00} ({(p?.Gain != null ? "slider" : "config")})";
        }

        internal static string SetThreshold(float db)
        {
            var p = FirstVisible();
            if (p?.Threshold != null) p.Threshold.value = db; else if (VoiceConfig.ThresholdDb != null) VoiceConfig.ThresholdDb.Value = VoiceMeter.ClampThreshold(db);
            return $"threshold {VoiceConfig.ThresholdValue:0} dB ({(p?.Threshold != null ? "slider" : "config")})";
        }

        internal static string Device(string arg)
        {
            var p = FirstVisible();
            string[] devs;
            try { devs = Microphone.devices; } catch { devs = new string[0]; }
            if (arg == "list" || string.IsNullOrEmpty(arg))
                return $"devices [{string.Join(" | ", devs)}] configured '{VoiceConfig.MicDeviceValue}'" +
                       (p?.Device != null ? $" dropdown {p.Device.value}/{p.Device.options.Count} '{p.Device.captionText?.text}'" : " (no visible page)");
            string name = arg == "default" ? "" : arg;
            if (p?.Device != null)
            {
                RefreshDevices(p, true);
                int i = p.DeviceNames.IndexOf(name);
                if (i >= 0) { p.Device.value = i; return $"dropdown -> {i} '{p.Device.captionText?.text}' configured '{VoiceConfig.MicDeviceValue}'"; }
            }
            if (VoiceConfig.MicDevice != null) VoiceConfig.MicDevice.Value = name;
            if (p != null) RefreshDevices(p, true);
            return $"configured '{VoiceConfig.MicDeviceValue}'" + (p?.Device != null ? $" dropdown '{p.Device.captionText?.text}'" : "");
        }

        private static float MarkerX(Page p, RectTransform area)
        {
            if (p.ThresholdMark == null) return -1f;
            Canvas.ForceUpdateCanvases();
            return area.InverseTransformPoint(p.ThresholdMark.position).x - area.rect.xMin;
        }

        internal static string Describe()
        {
            var sb = new StringBuilder();
            sb.Append($"pages {_pages.Count} visible={PageVisible} test={_testOn} capture {VoiceChat.CaptureName} testOnly={VoiceChat.TestOnly}" +
                      $" level {VoiceChat.LocalLevelDb:0.0} dB raw {VoiceChat.LocalRawDb:0.0} dB gain {VoiceConfig.MicGainValue:0.00} threshold {VoiceConfig.ThresholdValue:0} dB" +
                      $" gateOpen={VoiceChat.GateOpen} device '{VoiceConfig.MicDeviceValue}' (open: '{VoiceChat.CaptureDevice}') {VoiceChat.LoopbackStats()}");
            foreach (var p in _pages)
            {
                if (p.Tab == null) continue;
                sb.Append($"\n  {PathOf(p.Tab.transform)} visible={p.WasVisible}");
                if (p.Meter != null && p.Meter.parent is RectTransform area)
                {
                    float w = area.rect.width;
                    var handle = p.Threshold != null ? p.Threshold.transform.Find("Handle Slide Area/Handle") as RectTransform : null;
                    sb.Append($" | meter shown {p.ShownDb:0.0} dB fraction {VoiceMeter.Fraction(p.ShownDb):0.000} fill {p.Meter.rect.width:0.0}/{w:0} px" +
                              $" | marker x {MarkerX(p, area):0.0} px (expected {VoiceMeter.Fraction(VoiceConfig.ThresholdValue) * w:0.0}, fraction {VoiceMeter.Fraction(VoiceConfig.ThresholdValue):0.000})" +
                              $" handle anchor {(handle != null ? handle.anchorMin.x.ToString("0.000") : "?")} slider {p.Threshold?.value:0.0}");
                }
                if (p.Gain != null) sb.Append($" | gain slider {p.Gain.value:0.00} '{p.GainValue?.text}'");
                if (p.Device != null) sb.Append($" | device '{p.Device.captionText?.text}' ({p.Device.options.Count} options)");
                if (p.Test != null) sb.Append($" | test isOn={p.Test.isOn} interactable={p.Test.interactable} '{p.TestLabel?.text}'");
                if (p.Loop != null) sb.Append($" | loop isOn={p.Loop.isOn}");
            }
            return sb.ToString();
        }

        private static string Comps(GameObject go)
        {
            var sb = new StringBuilder();
            foreach (var c in go.GetComponents<Component>())
            {
                if (c == null) continue;
                if (sb.Length > 0) sb.Append(',');
                sb.Append(c.GetType().Name);
            }
            var rt = go.transform as RectTransform;
            if (rt != null) sb.Append($" rect {rt.rect.width:0}x{rt.rect.height:0} pos {rt.anchoredPosition.x:0},{rt.anchoredPosition.y:0}");
            var lg = go.GetComponent<HorizontalOrVerticalLayoutGroup>();
            if (lg != null) sb.Append($" layout spacing {lg.spacing} pad {lg.padding.left},{lg.padding.right},{lg.padding.top},{lg.padding.bottom} align {lg.childAlignment} ctrlH {lg.childControlHeight} forceH {lg.childForceExpandHeight} ctrlW {lg.childControlWidth} forceW {lg.childForceExpandWidth}");
            var le = go.GetComponent<LayoutElement>();
            if (le != null) sb.Append($" le min {le.minWidth}x{le.minHeight} pref {le.preferredWidth}x{le.preferredHeight} flex {le.flexibleWidth}x{le.flexibleHeight} ignore {le.ignoreLayout}");
            var csf = go.GetComponent<ContentSizeFitter>();
            if (csf != null) sb.Append($" fitter {csf.horizontalFit}/{csf.verticalFit}");
            return sb.ToString();
        }

        private static void Tree(StringBuilder sb, Transform t, int depth, int max)
        {
            sb.Append('\n').Append(' ', depth * 2).Append(t.name).Append(t.gameObject.activeSelf ? "" : " (off)").Append(" [").Append(Comps(t.gameObject)).Append(']');
            var tx = t.GetComponent<TMP_Text>();
            if (tx != null) sb.Append(" '").Append(tx.text).Append('\'');
            if (depth >= max) return;
            for (int i = 0; i < t.childCount; i++) Tree(sb, t.GetChild(i), depth + 1, max);
        }

        internal static string Dump()
        {
            var sb = new StringBuilder();
            foreach (var tg in Resources.FindObjectsOfTypeAll<UI_TabGroup>())
            {
                if (tg == null || !tg.gameObject.scene.IsValid() || tg.tabs == null) continue;
                foreach (var tab in tg.tabs)
                    if (tab?.tabObject != null && string.Equals(tab.name, "audio", StringComparison.OrdinalIgnoreCase))
                    {
                        sb.Append($"\nAUDIO TAB {PathOf(tab.tabObject.transform)} visible={Visible(tab.tabObject.transform)}");
                        Tree(sb, tab.tabObject.transform, 0, 3);
                    }
            }
            return sb.ToString();
        }

        internal static Button FindButtonByLabel(string label)
        {
            foreach (var b in UnityEngine.Object.FindObjectsByType<Button>(FindObjectsSortMode.None))
            {
                if (b == null || !b.gameObject.activeInHierarchy) continue;
                var t = b.GetComponentInChildren<TMP_Text>(true);
                if (t != null && string.Equals((t.text ?? "").Trim(), label, StringComparison.OrdinalIgnoreCase)) return b;
            }
            return null;
        }
    }
}
