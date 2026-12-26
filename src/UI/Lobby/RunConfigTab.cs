using System;
using System.Collections.Generic;
using ClimbTogether.Game.World;
using ClimbTogether.Networking;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ClimbTogether.UI.Lobby
{
    internal static class RunConfigTab
    {
        private const string RowPrefix = "CT_RunSetting_";
        private const float ScrollbarWidth = 8f;
        private static readonly Color RowColor = new Color(1f, 0.62f, 0f, 1f);
        private static readonly Color Idle = new Color(0.45f, 0.45f, 0.45f, 1f);
        private static readonly Dictionary<string, GamemodeSetting> _assets = new Dictionary<string, GamemodeSetting>();

        private static UI_GamemodeScreen_Panel _panel;
        private static GameObject _gameTitle, _header, _page;
        private static RectTransform _rows;
        private static ScrollRect _scroll;
        private static TMP_Text _gameTab, _configTab, _hostTag;
        private static Image _gameLine, _configLine;
        private static bool _open;
        private static float _next;
        private static string _why;

        internal static bool Built => _panel != null && _header != null && _page != null;

        internal static void Tick()
        {
            if (Time.unscaledTime < _next) return;
            _next = Time.unscaledTime + 0.2f;
            if (!Net.Active) { Remove(); return; }
            if (!NetScene.InMenu) return;
            var panel = GmScreen.CurrentPanel();
            if (panel == null || !GmScreen.SetupPageShown(panel)) return;
            if (!Built || _panel != panel) Fill(panel);
            if (!Built) return;
            bool tag = Net.IsClient;
            if (_hostTag != null && _hostTag.gameObject.activeSelf != tag) _hostTag.gameObject.SetActive(tag);
        }

        internal static void Fill(UI_GamemodeScreen_Panel panel)
        {
            if (!Net.Active || panel == null || panel.settingRoot == null || panel.gamemodeSettingAsset == null) return;
            var mode = panel.GetGamemode();
            if (mode == null || !mode.useGamemodeSettings) return;
            if (!Built || _panel != panel)
            {
                Remove();
                if (!Build(panel)) return;
            }
            for (int i = _rows.childCount - 1; i >= 0; i--)
            {
                var old = _rows.GetChild(i).gameObject;
                old.SetActive(false);
                UnityEngine.Object.Destroy(old);
            }
            foreach (var setting in RunSettings.All) Add(panel, mode, setting);
        }

        private static bool Build(UI_GamemodeScreen_Panel panel)
        {
            var tab = panel.settingRoot.parent;
            TMP_Text title = null;
            foreach (var t in tab.GetComponentsInChildren<TMP_Text>(true)) if (t.name == "Tab Title") { title = t; break; }
            if (title == null)
            {
                const string why = "the setup screen has no 'Tab Title'";
                if (_why != why) CtLog.Warn("[Lobby] run config tab: " + why);
                _why = why;
                return false;
            }
            _panel = panel;
            _gameTitle = title.gameObject;
            BuildHeader(title);
            BuildPage(panel, tab);
            _gameTitle.SetActive(false);
            Show(false);
            CtLog.Info("[Lobby] run config tab added");
            return true;
        }

        private static void BuildHeader(TMP_Text title)
        {
            _header = new GameObject("CT_RunConfigHeader", typeof(RectTransform));
            _header.transform.SetParent(title.transform.parent, false);
            GameUi.Stretch((RectTransform)_header.transform);
            var ignore = _header.AddComponent<LayoutElement>();
            ignore.ignoreLayout = true;
            Row(_header, 10f, 14, 14).childAlignment = TextAnchor.MiddleLeft;
            _gameTab = TabButton(title, title.text, () => Show(false), out _gameLine);
            _configTab = TabButton(title, "Run Config", () => Show(true), out _configLine);
            _hostTag = Label(title, _header.transform, "SET BY THE HOST");
            _hostTag.fontSize = title.fontSize * 0.62f;
            _hostTag.color = RowColor;
            _hostTag.alignment = TextAlignmentOptions.MidlineRight;
            _hostTag.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
            var rt = _hostTag.rectTransform;
            GameUi.Stretch(rt);
            rt.offsetMax = new Vector2(-16f, 0f);
            _hostTag.gameObject.SetActive(Net.IsClient);
        }

        private static HorizontalLayoutGroup Row(GameObject go, float spacing, int left, int right)
        {
            var g = go.AddComponent<HorizontalLayoutGroup>();
            g.padding = new RectOffset(left, right, 0, 0);
            g.spacing = spacing;
            g.childControlWidth = g.childControlHeight = true;
            g.childForceExpandWidth = false;
            g.childForceExpandHeight = true;
            return g;
        }

        private static TMP_Text Label(TMP_Text style, Transform parent, string text)
        {
            var go = new GameObject("CT_Label", typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var t = go.AddComponent<TextMeshProUGUI>();
            t.font = style.font;
            t.fontSharedMaterial = style.fontSharedMaterial;
            t.fontSize = style.fontSize;
            t.fontStyle = style.fontStyle;
            t.textWrappingMode = TextWrappingModes.NoWrap;
            t.raycastTarget = false;
            t.text = text;
            return t;
        }

        private static TMP_Text TabButton(TMP_Text style, string text, UnityEngine.Events.UnityAction onClick, out Image line)
        {
            var go = new GameObject("CT_Tab " + text, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(_header.transform, false);
            go.GetComponent<Image>().color = Color.clear;
            var label = Label(style, go.transform, text);
            label.alignment = TextAlignmentOptions.Center;
            Row(go, 0f, 8, 8);
            var lineGo = new GameObject("CT_Line", typeof(RectTransform), typeof(Image));
            lineGo.transform.SetParent(go.transform, false);
            lineGo.AddComponent<LayoutElement>().ignoreLayout = true;
            var lr = (RectTransform)lineGo.transform;
            lr.anchorMin = Vector2.zero;
            lr.anchorMax = new Vector2(1f, 0f);
            lr.pivot = new Vector2(0.5f, 0f);
            lr.sizeDelta = new Vector2(0f, 3f);
            lr.anchoredPosition = new Vector2(0f, 2f);
            line = lineGo.GetComponent<Image>();
            line.color = GameUi.Open;
            line.raycastTarget = false;
            var button = go.AddComponent<Button>();
            button.targetGraphic = label;
            var colors = button.colors;
            colors.normalColor = Color.white;
            colors.highlightedColor = colors.selectedColor = new Color(1.6f, 1.6f, 1.6f, 1f);
            colors.pressedColor = new Color(0.8f, 0.8f, 0.8f, 1f);
            button.colors = colors;
            button.onClick.AddListener(onClick);
            return label;
        }

        private static void BuildPage(UI_GamemodeScreen_Panel panel, Transform tab)
        {
            var source = (RectTransform)panel.settingRoot;
            _page = new GameObject("CT_RunConfigPage", typeof(RectTransform));
            _page.transform.SetParent(tab, false);
            _page.transform.SetSiblingIndex(source.GetSiblingIndex() + 1);
            var rt = (RectTransform)_page.transform;
            rt.anchorMin = source.anchorMin;
            rt.anchorMax = source.anchorMax;
            rt.pivot = source.pivot;
            rt.sizeDelta = source.sizeDelta;
            rt.anchoredPosition = source.anchoredPosition;
            _scroll = GameUi.ScrollView(_page.transform, 40f, ScrollbarWidth, 6f, out var viewport);
            var auto = _page.AddComponent<UI_AutoScrollToSelected>();
            auto.ignoreList = new List<Transform>();
            auto.onlyScrollOnController = true;
            var rows = new GameObject("CT_RunConfigRows", typeof(RectTransform));
            rows.transform.SetParent(viewport, false);
            _rows = (RectTransform)rows.transform;
            _rows.anchorMin = new Vector2(0f, 1f);
            _rows.anchorMax = Vector2.one;
            _rows.pivot = new Vector2(0.5f, 1f);
            _rows.offsetMin = _rows.offsetMax = Vector2.zero;
            var layout = rows.AddComponent<VerticalLayoutGroup>();
            var game = source.GetComponent<VerticalLayoutGroup>();
            if (game != null)
            {
                layout.padding = new RectOffset(game.padding.left, game.padding.right, game.padding.top, game.padding.top);
                layout.spacing = game.spacing;
                layout.childAlignment = game.childAlignment;
                layout.childControlWidth = game.childControlWidth;
                layout.childControlHeight = game.childControlHeight;
                layout.childForceExpandWidth = game.childForceExpandWidth;
                layout.childForceExpandHeight = false;
                layout.childScaleWidth = game.childScaleWidth;
                layout.childScaleHeight = game.childScaleHeight;
            }
            rows.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            _scroll.content = _rows;
        }

        internal static void Show(bool config)
        {
            if (!Built) return;
            _open = config;
            _panel.settingRoot.gameObject.SetActive(!config);
            _page.SetActive(config);
            Paint(_gameTab, _gameLine, !config);
            Paint(_configTab, _configLine, config);
        }

        private static void Paint(TMP_Text label, Image line, bool selected)
        {
            label.color = selected ? Color.white : Idle;
            line.enabled = selected;
        }

        internal static void Remove()
        {
            if (_header != null) UnityEngine.Object.Destroy(_header);
            if (_page != null) UnityEngine.Object.Destroy(_page);
            if (_gameTitle != null) _gameTitle.SetActive(true);
            if (_panel != null && _panel.settingRoot != null) _panel.settingRoot.gameObject.SetActive(true);
            _panel = null;
            _gameTitle = _header = _page = null;
            _rows = null;
            _scroll = null;
            _gameTab = _configTab = _hostTag = null;
            _gameLine = _configLine = null;
            _open = false;
        }

        private static GamemodeSetting Asset(RunSetting setting)
        {
            if (!_assets.TryGetValue(setting.Id, out var asset) || asset == null)
            {
                asset = ScriptableObject.CreateInstance<GamemodeSetting>();
                asset.name = setting.Id;
                asset.id = setting.Id;
                asset.title = setting.Title;
                asset.description = setting.Description;
                asset.exclusiveSettings = new List<string>();
                asset.nameAppend = "";
                asset.leaderboardAppendID = "";
                asset.allowDownstream = true;
                var unlock = ScriptableObject.CreateInstance<ProgressionUnlock>();
                unlock.unlockRequirements = new List<ProgressionUnlock.UnlockRequirement>();
                unlock.unlockHint = "";
                asset.unlock = unlock;
                UnityEngine.Object.DontDestroyOnLoad(asset);
                UnityEngine.Object.DontDestroyOnLoad(unlock);
                _assets[setting.Id] = asset;
            }
            asset.color = RowColor;
            return asset;
        }

        private static GamemodeSetting.GamemodeSettingSaveData FindOrAdd(StatManager.SaveData save, string gamemode, string id)
        {
            bool found = save.TryGetGamemodeSettingSaveData(gamemode, id, out var saved);
            if (!found) save.TryGetGamemodeSettingSaveData(gamemode, id, out saved);
            return saved;
        }

        private static void Add(UI_GamemodeScreen_Panel panel, M_Gamemode mode, RunSetting setting)
        {
            var save = StatManager.saveData;
            if (!Net.IsClient && save != null)
            {
                var saved = FindOrAdd(save, mode.gamemodeName, setting.Id);
                if (saved != null) saved.state = setting.HostChoice;
            }
            var row = UnityEngine.Object.Instantiate(panel.gamemodeSettingAsset, _rows);
            row.name = RowPrefix + setting.Id;
            row.Initialize(Asset(setting), panel);
            row.toggle.onValueChanged.AddListener(on => { if (!Net.IsClient) setting.Choose(on); });
        }

        internal static string Describe()
        {
            if (!Built) return "no run config tab";
            var sb = new System.Text.StringBuilder();
            float view = _scroll.viewport.rect.height, content = _rows.rect.height;
            sb.Append($"open={_open} game rows={(_panel.settingRoot.gameObject.activeInHierarchy ? "shown" : "hidden")} view={view:0} content={content:0} scrolled={_rows.anchoredPosition.y:0} bar={_scroll.verticalScrollbar.gameObject.activeSelf} rows=[");
            foreach (Transform t in _rows)
            {
                var row = t.GetComponent<UI_GamemodeSetting>();
                if (row != null && t.gameObject.activeSelf) sb.Append($"{row.titleText.text}={row.toggle.isOn}{(row.toggle.interactable ? "" : "(locked)")} ");
            }
            return sb.ToString().TrimEnd() + "]";
        }

        internal static void ScrollTo(float fromTop)
        {
            if (Built) _scroll.verticalNormalizedPosition = 1f - Mathf.Clamp01(fromTop);
        }
    }

    [HarmonyPatch(typeof(UI_GamemodeScreen_Panel), nameof(UI_GamemodeScreen_Panel.FillSettings))]
    internal static class Patch_GamemodePanel_FillSettings_RunConfig
    {
        private static void Postfix(UI_GamemodeScreen_Panel __instance)
        {
            try { RunConfigTab.Fill(__instance); }
            catch (Exception e) { CtLog.Warn("[Lobby] run config tab: " + e.Message); }
        }
    }
}
