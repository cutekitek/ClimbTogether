using System;
using System.Collections.Generic;
using System.Text;
using ClimbTogether.Networking;
using DarkMachine.UI;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace ClimbTogether.UI.Voice
{
    /// <summary>
    /// A "Voice Chat" section in the game's own Settings → VIDEO/AUDIO → Audio tab (main menu and pause menu), below
    /// "Other" (the tab is three fixed columns side by side, and the third one has the free room):
    /// <list type="bullet">
    /// <item>Mic Volume: <c>[Voice] MicrophoneGain</c>, 0–400 % (default 200 %);</item>
    /// <item>Input Device: Default + <c>Microphone.devices</c> (<c>[Voice] MicrophoneDevice</c>); a chosen device
    /// restarts the capture and always uses Unity capture + ADPCM (Steam voice records the system default only);</item>
    /// <item>Voice Activation: a live input level meter, and the threshold slider over the same dB scale, so its handle
    /// (with a vertical marker) sits at the threshold; drag it to change <c>[Voice] ActivationThresholdDb</c>;</item>
    /// <item>Test Microphone: opens the microphone for the meter while this tab is visible, even outside a session
    /// (the only exception to "no microphone outside a session with voice on"); nothing is sent; switched off when the
    /// tab closes. In a session with the microphone already live, the meter shows the live capture;</item>
    /// <item>Hear Myself: loopback of your own voice after the gate and the codec (<c>[Voice] MicTestLoopback</c>, off by
    /// default).</item>
    /// </list>
    /// The rows are copies of the tab's own rows (Music Volume slider, Screen Resolution dropdown, a subtitle toggle,
    /// the column header), made under an inactive holder; every game script on them (the setting binders that write
    /// <c>SettingsManager.settings</c>) is destroyed before the copy is ever enabled, and the persistent listeners copied
    /// with them are switched off. The game's settings file is never touched; values live in our config.
    /// Pages are found by polling (no patch): every <c>UI_TabGroup</c> tab named "audio".
    /// </summary>
    internal static class VoiceSettingsPage
    {
        private const string Marker = "CT_VoiceSection";
        private static readonly Color MeterIdle = new Color(0.62f, 0.62f, 0.6f, 0.95f);
        private static readonly Color MeterOpen = new Color(0.33f, 0.9f, 0.38f, 1f);
        private static readonly Color MarkerColor = new Color(1f, 0.85f, 0.3f, 1f);

        private sealed class Page
        {
            public GameObject Tab;
            public Transform Column;
            public readonly List<GameObject> Made = new List<GameObject>();
            public SubmitSlider Gain, Threshold;
            public TMP_Text GainValue, ThresholdValue, ThresholdLabel, TestLabel;
            public TMP_Dropdown Device;
            public List<string> DeviceNames = new List<string>();
            public string DeviceKey;
            public Toggle Test, Loop;
            public RectTransform Meter, ThresholdMark, Handle;
            public Image MeterImage;
            public bool WasVisible;
            public float ShownDb = VoiceMeter.MinDb;
        }

        private static readonly List<Page> _pages = new List<Page>();
        private static float _nextScan;
        private static bool _testOn;
        private static string _pendingTab;
        private static float _pendingUntil;
        private static bool _applying;

        /// <summary>An audio settings page with our section is on screen.</summary>
        internal static bool PageVisible { get; private set; }
        /// <summary>The mic test is on and its page is visible.</summary>
        internal static bool TestRequested => _testOn && PageVisible;

        // ================================================================ per frame

        internal static void Update()
        {
            float now = Time.unscaledTime;
            if (now >= _nextScan)
            {
                _nextScan = now + 1f;
                try { Scan(); } catch (Exception e) { CtLog.Debug("[Voice] settings scan: " + e.Message); }
            }
            if (_pendingTab != null) TryPendingTab(now);
            bool any = false;
            for (int i = _pages.Count - 1; i >= 0; i--)
            {
                var p = _pages[i];
                if (p.Tab == null || p.Column == null) { _pages.RemoveAt(i); continue; }
                bool vis = Visible(p.Tab.transform);
                if (vis != p.WasVisible)
                {
                    p.WasVisible = vis;
                    CtLog.Info($"[Voice] audio settings page {(vis ? "opened" : "closed")}: {PathOf(p.Tab.transform)}");
                    if (vis) RefreshDevices(p, true);
                }
                if (!vis) continue;
                any = true;
                try { Sync(p); } catch (Exception e) { CtLog.Debug("[Voice] settings sync: " + e.Message); }
            }
            if (PageVisible && !any && _testOn) { _testOn = false; CtLog.Info("[Voice] mic test off (audio settings page closed)"); }
            PageVisible = any;
        }

        /// <summary>Visible on screen: active, and no CanvasGroup above it hidden.</summary>
        private static bool Visible(Transform t)
        {
            if (!t.gameObject.activeInHierarchy) return false;
            for (var p = t; p != null; p = p.parent)
            {
                var g = p.GetComponent<CanvasGroup>();
                if (g == null) continue;
                if (g.alpha < 0.05f) return false;
                if (g.ignoreParentGroups) break;
            }
            return true;
        }

        // ================================================================ building

        private static void Scan()
        {
            foreach (var tg in Resources.FindObjectsOfTypeAll<UI_TabGroup>())
            {
                if (tg == null || !tg.gameObject.scene.IsValid() || tg.tabs == null) continue;
                foreach (var tab in tg.tabs)
                {
                    if (tab == null || tab.tabObject == null || !string.Equals(tab.name, "audio", StringComparison.OrdinalIgnoreCase)) continue;
                    bool known = false;
                    foreach (var p in _pages) if (p.Tab == tab.tabObject) { known = true; break; }
                    if (known) continue;
                    var page = Build(tab.tabObject);
                    if (page != null) _pages.Add(page);
                }
            }
        }

        private static Page Build(GameObject tab)
        {
            var old = tab.transform.GetComponentsInChildren<Transform>(true);
            foreach (var t in old) if (t != null && t.name.StartsWith(Marker, StringComparison.Ordinal)) UnityEngine.Object.Destroy(t.gameObject);

            // templates (all inside the settings screen)
            Transform column = tab.transform.Find("Other");
            if (column == null)
                for (int i = tab.transform.childCount - 1; i >= 0 && column == null; i--)
                    if (tab.transform.GetChild(i).GetComponent<VerticalLayoutGroup>() != null) column = tab.transform.GetChild(i);
            if (column == null || column.childCount == 0) { CtLog.Warn("[Voice] audio settings: no column to extend in " + PathOf(tab.transform)); return null; }
            GameObject header = column.GetChild(0).gameObject;
            GameObject sliderRow = null, toggle = null, dropdownRow = null;
            foreach (var b in tab.GetComponentsInChildren<SliderSettingBinder>(true))
                if (b != null && b.transform.parent != null && (sliderRow == null || b.settingName == "musicVolume")) sliderRow = b.transform.parent.gameObject;
            foreach (var tg in tab.GetComponentsInChildren<Toggle>(true))
                if (tg != null && tg.transform.parent != column && (toggle == null || tg.name == "Subtitles-Ambient")) toggle = tg.gameObject;
            var root = tab.transform.parent != null ? tab.transform.parent : tab.transform;
            var res = root.GetComponentInChildren<Settings_Resolution>(true);
            if (res != null) dropdownRow = res.gameObject;
            if (sliderRow == null || toggle == null) { CtLog.Warn($"[Voice] audio settings: templates missing (slider {sliderRow != null}, toggle {toggle != null})"); return null; }

            var p = new Page { Tab = tab, Column = column };
            try
            {
                p.Made.Add(Spacer(column, 30f));
                var h = Clone(header, column, "Header");
                p.Made.Add(h);
                SetText(h.GetComponent<TMP_Text>(), "Voice Chat");
                Compact(h, 30f);

                var g = Clone(sliderRow, column, "MicVolume");
                p.Made.Add(g);
                SliderRow(g, "Mic Volume", out p.Gain, out p.GainValue);
                Compact(g, 50f);
                if (p.Gain != null)
                {
                    p.Gain.minValue = VoiceMicGain.Min; p.Gain.maxValue = VoiceMicGain.Max;
                    p.Gain.SetValueWithoutNotify(VoiceConfig.MicGainValue);
                    p.Gain.onValueChanged.AddListener(OnGain);
                }

                if (dropdownRow != null)
                {
                    var d = Clone(dropdownRow, column, "InputDevice");
                    p.Made.Add(d);
                    SetText(d.GetComponent<TMP_Text>(), "Input Device");
                    p.Device = d.GetComponentInChildren<TMP_Dropdown>(true);
                    if (p.Device != null)
                    {
                        Mute(p.Device.onValueChanged);
                        var page = p;
                        p.Device.onValueChanged.AddListener(i => OnDevice(page, i));
                        RefreshDevices(p, true);
                    }
                    Compact(d, 56f);
                }
                else CtLog.Warn("[Voice] audio settings: no dropdown template (Screen Resolution); input device row skipped");

                var l = Clone(sliderRow, column, "Activation");
                p.Made.Add(l);
                SliderRow(l, "Voice Activation", out p.Threshold, out p.ThresholdValue);
                p.ThresholdLabel = l.GetComponent<TMP_Text>();
                Compact(l, 50f);
                if (p.Threshold != null)
                {
                    p.Threshold.minValue = VoiceMeter.MinDb; p.Threshold.maxValue = VoiceMeter.MaxDb;
                    p.Threshold.SetValueWithoutNotify(VoiceConfig.ThresholdValue);
                    p.Threshold.onValueChanged.AddListener(OnThreshold);
                    BuildMeter(p);
                }

                // the two toggles share one line (the column has no room for two)
                var pair = new GameObject(Marker + "_Toggles", typeof(RectTransform));
                pair.transform.SetParent(column, false);
                ((RectTransform)pair.transform).sizeDelta = new Vector2(255f, 28f);
                p.Made.Add(pair);

                var t = Clone(toggle, pair.transform, "MicTest");
                p.Test = t.GetComponent<Toggle>();
                p.TestLabel = ToggleLabel(t, "Test Mic", 0f, 92f);
                Mute(p.Test.onValueChanged);
                p.Test.SetIsOnWithoutNotify(false);
                p.Test.onValueChanged.AddListener(OnTest);

                var lb = Clone(toggle, pair.transform, "Loopback");
                p.Loop = lb.GetComponent<Toggle>();
                ToggleLabel(lb, "Hear Myself", 126f, 104f);
                Mute(p.Loop.onValueChanged);
                p.Loop.SetIsOnWithoutNotify(VoiceConfig.TestLoopbackValue);
                p.Loop.onValueChanged.AddListener(OnLoop);
            }
            catch (Exception e)
            {
                CtLog.Warn("[Voice] audio settings: building the voice section failed: " + e);
                foreach (var go in p.Made) if (go != null) UnityEngine.Object.Destroy(go);
                return null;
            }
            CtLog.Info($"[Voice] audio settings: voice section added to '{PathOf(column)}' ({p.Made.Count} rows, device selector {(p.Device != null ? "yes" : "no")})");
            return p;
        }

        private static GameObject Spacer(Transform parent, float h)
        {
            var go = new GameObject(Marker + "_Spacer", typeof(RectTransform), typeof(LayoutElement));
            go.transform.SetParent(parent, false);
            var le = go.GetComponent<LayoutElement>();
            le.minHeight = h; le.preferredHeight = h;
            ((RectTransform)go.transform).sizeDelta = new Vector2(100f, h); // the columns don't control heights: the rect counts
            return go;
        }

        /// <summary>A copy of <paramref name="src"/> under <paramref name="parent"/>, its game scripts destroyed before it is ever enabled.</summary>
        private static GameObject Clone(GameObject src, Transform parent, string name)
        {
            var holder = new GameObject("CT.CloneHolder");
            holder.SetActive(false);
            try
            {
                var go = UnityEngine.Object.Instantiate(src, holder.transform, false);
                go.name = Marker + "_" + name;
                var gameAsm = typeof(SliderSettingBinder).Assembly;
                foreach (var mb in go.GetComponentsInChildren<MonoBehaviour>(true))
                {
                    if (mb == null || mb.GetType().Assembly != gameAsm) continue;
                    string n = mb.GetType().Name;
                    if (n == "UI_CopySelectedColor" || n == "UI_AutoScrollToSelected") continue; // cosmetic / navigation only
                    UnityEngine.Object.DestroyImmediate(mb);
                }
                go.SetActive(true);
                go.transform.SetParent(parent, false);
                go.transform.SetAsLastSibling();
                return go;
            }
            finally { UnityEngine.Object.Destroy(holder); }
        }

        /// <summary>Switches off the persistent (scene-authored) listeners copied with a control.</summary>
        private static void Mute(UnityEventBase ev)
        {
            if (ev == null) return;
            for (int i = 0; i < ev.GetPersistentEventCount(); i++) ev.SetPersistentListenerState(i, UnityEventCallState.Off);
        }

        private static void SetText(TMP_Text t, string s) { if (t != null && t.text != s) t.text = s; }

        /// <summary>Row height: the columns' layout groups place children by their rect height (they don't control
        /// heights), so the rect is what counts; the LayoutElement is kept consistent.</summary>
        private static void Compact(GameObject row, float h)
        {
            var rt = (RectTransform)row.transform;
            rt.sizeDelta = new Vector2(rt.sizeDelta.x, h);
            var le = row.GetComponent<LayoutElement>();
            if (le == null) return;
            le.preferredHeight = h;
            if (le.minHeight > h) le.minHeight = h;
        }

        private static void SliderRow(GameObject row, string label, out SubmitSlider slider, out TMP_Text value)
        {
            SetText(row.GetComponent<TMP_Text>(), label);
            slider = row.GetComponentInChildren<SubmitSlider>(true);
            value = null;
            for (int i = 0; i < row.transform.childCount && value == null; i++)
                value = row.transform.GetChild(i).GetComponent<TMP_Text>();
            if (slider != null) Mute(slider.onValueChanged);
        }

        /// <summary>Sets a cloned toggle's label, moves the toggle to <paramref name="x"/> in its line and narrows the
        /// label to <paramref name="labelWidth"/> (the label is a child of the check box, centred right of it).</summary>
        private static TMP_Text ToggleLabel(GameObject toggle, string label, float x, float labelWidth)
        {
            TMP_Text t = null;
            foreach (var c in toggle.GetComponentsInChildren<TMP_Text>(true)) { t = c; break; }
            SetText(t, label);
            var rt = (RectTransform)toggle.transform;
            rt.anchorMin = rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0f, 1f);
            rt.sizeDelta = new Vector2(labelWidth + 34f, 28f);
            rt.anchoredPosition = new Vector2(x, 0f);
            if (t != null)
            {
                var lr = t.rectTransform;
                float left = lr.anchoredPosition.x - lr.sizeDelta.x * lr.pivot.x; // keep the gap to the check box
                lr.sizeDelta = new Vector2(labelWidth, lr.sizeDelta.y);
                lr.anchoredPosition = new Vector2(left + labelWidth * lr.pivot.x, lr.anchoredPosition.y);
                t.textWrappingMode = TextWrappingModes.NoWrap;
            }
            return t;
        }

        /// <summary>The level bar and the threshold marker, in the slider's handle area (the frame the handle moves in),
        /// so a level at the threshold fills the bar exactly up to the handle.</summary>
        private static void BuildMeter(Page p)
        {
            var st = p.Threshold.transform;
            var area = st.Find("Handle Slide Area") as RectTransform;
            if (area == null) { CtLog.Warn("[Voice] audio settings: slider has no 'Handle Slide Area'; meter skipped"); return; }
            var fill = st.Find("Fill Area/Fill");
            if (fill != null) { var fi = fill.GetComponent<Image>(); if (fi != null) fi.enabled = false; }

            var m = new GameObject(Marker + "_Meter", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
            m.transform.SetParent(area, false);
            m.transform.SetAsFirstSibling();
            p.Meter = (RectTransform)m.transform;
            p.Meter.pivot = new Vector2(0f, 0.5f);
            p.Meter.anchorMin = new Vector2(0f, 0.5f);
            p.Meter.anchorMax = new Vector2(0f, 0.5f);
            p.Meter.sizeDelta = new Vector2(0f, 10f);
            p.Meter.anchoredPosition = Vector2.zero;
            p.MeterImage = m.GetComponent<Image>();
            p.MeterImage.raycastTarget = false;
            p.MeterImage.color = MeterIdle;

            // a vertical line at the threshold, under the handle (the handle's X is rotated, so the line is its sibling,
            // and follows the handle's anchor every frame: also while dragging)
            p.Handle = area.Find("Handle") as RectTransform;
            var k = new GameObject(Marker + "_ThresholdMarker", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
            k.transform.SetParent(area, false);
            if (p.Handle != null) k.transform.SetSiblingIndex(p.Handle.GetSiblingIndex()); // drawn before (under) the handle
            p.ThresholdMark = (RectTransform)k.transform;
            p.ThresholdMark.anchorMin = p.ThresholdMark.anchorMax = new Vector2(VoiceMeter.Fraction(VoiceConfig.ThresholdValue), 0.5f);
            p.ThresholdMark.pivot = new Vector2(0.5f, 0.5f);
            p.ThresholdMark.sizeDelta = new Vector2(3f, 28f);
            p.ThresholdMark.anchoredPosition = Vector2.zero;
            var ki = k.GetComponent<Image>();
            ki.raycastTarget = false;
            ki.color = MarkerColor;
        }

        // ================================================================ sync

        private static void Sync(Page p)
        {
            _applying = true;
            try
            {
                float g = VoiceConfig.MicGainValue;
                if (p.Gain != null && Mathf.Abs(p.Gain.value - g) > 0.001f) p.Gain.SetValueWithoutNotify(g);
                SetText(p.GainValue, VoiceMicGain.Percent(g));
                float th = VoiceConfig.ThresholdValue;
                if (p.Threshold != null && Mathf.Abs(p.Threshold.value - th) > 0.01f) p.Threshold.SetValueWithoutNotify(th);
                bool ptt = VoiceConfig.ModeValue == VoiceInputMode.PushToTalk;
                SetText(p.ThresholdValue, th.ToString("0") + " dB");
                SetText(p.ThresholdLabel, ptt ? "Voice Activation (PTT)" : "Voice Activation");
                bool live = VoiceChat.Capturing && !VoiceChat.TestOnly;
                if (p.Test != null)
                {
                    bool on = live || _testOn;
                    if (p.Test.isOn != on) p.Test.SetIsOnWithoutNotify(on);
                    if (p.Test.interactable == live) p.Test.interactable = !live;
                    SetText(p.TestLabel, live ? "Mic Live" : _testOn && !VoiceChat.Capturing ? "No Mic" : "Test Mic");
                }
                if (p.Loop != null && p.Loop.isOn != VoiceConfig.TestLoopbackValue) p.Loop.SetIsOnWithoutNotify(VoiceConfig.TestLoopbackValue);
                if (Time.frameCount % 120 == 0) RefreshDevices(p, false);
                else if (p.Device != null && p.DeviceNames.Count > 0)
                {
                    int want = p.DeviceNames.IndexOf(VoiceConfig.MicDeviceValue);
                    if (want < 0) RefreshDevices(p, true);
                    else if (p.Device.value != want) { p.Device.SetValueWithoutNotify(want); p.Device.RefreshShownValue(); }
                }
            }
            finally { _applying = false; }

            float level = VoiceChat.Capturing ? VoiceChat.LocalLevelDb : VoiceMeter.MinDb;
            p.ShownDb = VoiceMeter.Smooth(p.ShownDb, level, Time.unscaledDeltaTime);
            if (p.Meter != null)
            {
                float f = VoiceMeter.Fraction(p.ShownDb);
                p.Meter.anchorMax = new Vector2(f, 0.5f);
                p.Meter.sizeDelta = new Vector2(0f, 10f);
                bool open = VoiceChat.GateOpen; // the gate (or push-to-talk) passes frames: what the others would hear
                p.MeterImage.color = open ? MeterOpen : MeterIdle;
            }
            PlaceMarker(p);
        }

        private static void PlaceMarker(Page p)
        {
            if (p.ThresholdMark == null) return;
            float x = p.Handle != null ? p.Handle.anchorMin.x : VoiceMeter.Fraction(VoiceConfig.ThresholdValue);
            if (Mathf.Abs(p.ThresholdMark.anchorMin.x - x) > 1e-4f) p.ThresholdMark.anchorMin = p.ThresholdMark.anchorMax = new Vector2(x, 0.5f);
        }

        private static void RefreshDevices(Page p, bool force)
        {
            if (p.Device == null) return;
            string[] devs;
            try { devs = Microphone.devices; } catch { devs = new string[0]; } // enumeration only: never opens a device
            string key = string.Join("\n", devs) + "\n|" + VoiceConfig.MicDeviceValue;
            if (!force && key == p.DeviceKey) return;
            p.DeviceKey = key;
            var labels = VoiceDeviceList.Options(devs, VoiceConfig.MicDeviceValue, out int sel, out p.DeviceNames);
            _applying = true;
            try
            {
                p.Device.ClearOptions();
                p.Device.AddOptions(labels);
                p.Device.SetValueWithoutNotify(sel);
                p.Device.RefreshShownValue();
            }
            finally { _applying = false; }
        }

        // ================================================================ input (same setters for clicks and dev actions)

        private static void OnGain(float v)
        {
            if (_applying || VoiceConfig.MicGain == null) return;
            float g = VoiceMicGain.Snap(v);
            if (Mathf.Abs(g - VoiceConfig.MicGain.Value) < 0.001f) return;
            VoiceConfig.MicGain.Value = g;
            CtLog.Info($"[Voice] settings: mic volume {VoiceMicGain.Percent(g)} ({VoiceMicGain.ToDb(g):+0.0;-0.0} dB)");
        }

        private static void OnThreshold(float v)
        {
            if (_applying || VoiceConfig.ThresholdDb == null) return;
            float t = VoiceMeter.ClampThreshold(v);
            foreach (var p in _pages) // snap the handle (1 dB steps, at most -10 dB) and move the marker with it at once
            {
                if (p.Threshold != null && Mathf.Abs(p.Threshold.value - t) > 0.01f) p.Threshold.SetValueWithoutNotify(t);
                PlaceMarker(p);
            }
            if (Mathf.Abs(t - VoiceConfig.ThresholdDb.Value) < 0.01f) return;
            VoiceConfig.ThresholdDb.Value = t;
            CtLog.Info($"[Voice] settings: voice activation threshold {t:0} dB");
        }

        private static void OnDevice(Page p, int i)
        {
            if (_applying || VoiceConfig.MicDevice == null || i < 0 || i >= p.DeviceNames.Count) return;
            string d = p.DeviceNames[i];
            if (d == VoiceConfig.MicDeviceValue) return;
            VoiceConfig.MicDevice.Value = d;
            CtLog.Info($"[Voice] settings: input device {(d.Length == 0 ? "Default" : "'" + d + "'")}" +
                       (d.Length == 0 ? "" : " (Unity capture + ADPCM: Steam voice records the default device only)"));
        }

        private static void OnTest(bool on)
        {
            if (_applying) return;
            if (VoiceChat.Capturing && !VoiceChat.TestOnly) return; // live in a session: nothing to test separately
            _testOn = on;
            CtLog.Info("[Voice] settings: mic test " + (on ? "on" : "off"));
        }

        private static void OnLoop(bool on)
        {
            if (_applying || VoiceConfig.TestLoopback == null) return;
            VoiceConfig.TestLoopback.Value = on;
            CtLog.Info("[Voice] settings: hear myself " + (on ? "on" : "off"));
        }

        // ================================================================ dev

        private static Page FirstVisible()
        {
            foreach (var p in _pages) if (p.Tab != null && p.WasVisible) return p;
            return null;
        }

        /// <summary>Dev: open Settings (pause menu in a run, else the main menu) and select a tab of VIDEO/AUDIO.</summary>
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

        /// <summary>Dev: select a tab of the visible settings screen (audio / video).</summary>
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
            p.Test.isOn = on; // same path as a click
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

        /// <summary>Dev: list / choose the input device (through the dropdown when the page is visible).</summary>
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
            if (VoiceConfig.MicDevice != null) VoiceConfig.MicDevice.Value = name; // a device that isn't present: config only
            if (p != null) RefreshDevices(p, true);
            return $"configured '{VoiceConfig.MicDeviceValue}'" + (p?.Device != null ? $" dropdown '{p.Device.captionText?.text}'" : "");
        }

        /// <summary>The marker's measured position from the left of the meter's frame (layout-resolved).</summary>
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

        // ================================================================ helpers (also used by dev actions)

        internal static string PathOf(Transform t)
        {
            var sb = new StringBuilder();
            for (var p = t; p != null; p = p.parent) sb.Insert(0, "/" + p.name);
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

        /// <summary>Dev: the audio tabs' hierarchy (to check the injected section).</summary>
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
