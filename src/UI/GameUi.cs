using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using DarkMachine.UI;

namespace ClimbTogether.UI
{
    internal sealed class GameUiKit
    {
        public RectTransform Canvas, Pane, Content, Bar;
        public TMP_Text Title, PageTitle;
        public Button Close;
        public GameObject Overlay;
        public TMP_Text OverlayText;
        public GameObject BigButton, SmallButton, Header, Toggle, SliderRow;
        public TMP_Text LabelStyle;
        public Sprite FieldSprite;
        public Transform Source;
        public float SourceScale = 1f;
        public GameObject PaneTemplate;
        public TMP_Text HudStyle;
    }

    internal sealed class RightClickHandler : MonoBehaviour, IPointerClickHandler
    {
        public Action OnRightClick;

        public void OnPointerClick(PointerEventData e)
        {
            if (e.button == PointerEventData.InputButton.Right) OnRightClick?.Invoke();
        }
    }

    internal static class GameUi
    {
        public static readonly Color Open = new Color(0.698f, 0.115f, 0.115f, 1f);
        public static readonly Color BigClosed = new Color(0.264f, 0.264f, 0.264f, 1f);
        public static readonly Color SmallClosed = new Color(0.387f, 0.387f, 0.387f, 1f);
        public static readonly Color White = Color.white;
        public static readonly Color Dim = new Color(0.55f, 0.55f, 0.55f, 1f);
        public static readonly Color Good = new Color(0.45f, 0.9f, 0.45f, 1f);
        public static readonly Color Bad = new Color(1f, 0.22f, 0.2f, 1f);
        public static readonly Color Accent = new Color(1f, 0.852f, 0.278f, 1f);

        private static readonly HashSet<string> Keep = new HashSet<string> { "UT_ButtonAudio", "UI_AnimateOnSelect" };

        public static GameUiKit Kit { get; private set; }

        private const string RootName = "ClimbTogether.MultiplayerMenu";
        private static float _nextTry;
        private static string _lastWhy;

        public static GameUiKit EnsureKit()
        {
            if (Kit != null && Kit.Canvas != null) return Kit;
            Kit = null;
            if (Time.unscaledTime < _nextTry) return null;
            _nextTry = Time.unscaledTime + 1f;
            var kit = Build(RootName, out string why);
            if (kit == null)
            {
                if (why != _lastWhy) CtLog.Warn("[UI] game UI templates unavailable: " + why);
                _lastWhy = why;
                return null;
            }
            _lastWhy = null;
            kit.Canvas.gameObject.SetActive(false);
            CtLog.Info("[UI] game UI templates ready");
            return kit;
        }

        public static string LastError => _lastWhy;

        public static GameUiKit Build(string name, out string why)
        {
            why = null;
            Transform menu = null;
            foreach (var m in Resources.FindObjectsOfTypeAll<UI_SettingsMenu>())
                if (m != null && m.gameObject.scene.IsValid()) { menu = m.transform; break; }
            if (menu == null) { why = "the game's settings menu is not loaded"; return null; }
            var srcPane = FindDeep(menu, "Settings Pane");
            if (srcPane == null) { why = "the settings menu has no 'Settings Pane'"; return null; }

            var root = new GameObject(name, typeof(RectTransform));
            UnityEngine.Object.DontDestroyOnLoad(root);
            var canvas = root.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 500;
            var scaler = root.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1280f, 720f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 1f;
            var gameScaler = menu.GetComponentInParent<Canvas>(true)?.rootCanvas?.GetComponent<CanvasScaler>();
            if (gameScaler != null)
            {
                scaler.uiScaleMode = gameScaler.uiScaleMode;
                scaler.referenceResolution = gameScaler.referenceResolution;
                scaler.screenMatchMode = gameScaler.screenMatchMode;
                scaler.matchWidthOrHeight = gameScaler.matchWidthOrHeight;
                scaler.scaleFactor = gameScaler.scaleFactor;
                scaler.referencePixelsPerUnit = gameScaler.referencePixelsPerUnit;
                CtLog.Info($"[UI] canvas scaler from the game: {gameScaler.uiScaleMode} {gameScaler.referenceResolution} {gameScaler.screenMatchMode} match {gameScaler.matchWidthOrHeight}");
            }
            root.AddComponent<GraphicRaycaster>();

            var templates = new GameObject("Templates", typeof(RectTransform));
            templates.SetActive(false);
            templates.transform.SetParent(root.transform, false);

            var kit = new GameUiKit { Canvas = (RectTransform)root.transform, Source = menu };
            try
            {
                var shade = new GameObject("Shade", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
                shade.transform.SetParent(root.transform, false);
                Stretch((RectTransform)shade.transform);
                shade.GetComponent<Image>().color = new Color(0f, 0f, 0f, 0.4f);

                var pane = UnityEngine.Object.Instantiate(srcPane.gameObject, templates.transform, false);
                pane.name = "Pane";
                var srcOverlay = FindDeep(menu, "RebindOverlay");
                var overlay = srcOverlay != null ? UnityEngine.Object.Instantiate(srcOverlay.gameObject, templates.transform, false) : null;

                var p = pane.transform;
                kit.BigButton = Pick(Find(p, "Tab Selection Hor/Video / Audio") ?? FirstButton(Find(p, "Tab Selection Hor")), templates);
                kit.SmallButton = Pick(Find(p, "Video Settings/Controls Page Tab Selector/Video") ?? FirstButton(Find(p, "Video Settings/Controls Page Tab Selector")), templates);
                var audio = Find(p, "Video Settings/Main Panel/Tab - Audio");
                GameObject sliderRow = null, toggle = null, header = null;
                if (audio != null)
                {
                    foreach (var b in audio.GetComponentsInChildren<SliderSettingBinder>(true))
                        if (b != null && b.transform.parent != null && !Ours(b.transform) && (sliderRow == null || b.settingName == "musicVolume")) sliderRow = b.transform.parent.gameObject;
                    foreach (var tg in audio.GetComponentsInChildren<Toggle>(true))
                        if (tg != null && !Ours(tg.transform) && (toggle == null || tg.name == "Subtitles-Ambient")) toggle = tg.gameObject;
                    for (int i = 0; i < audio.childCount && header == null; i++)
                    {
                        var col = audio.GetChild(i);
                        if (col.childCount > 0 && col.GetChild(0).GetComponent<TMP_Text>() != null && !Ours(col.GetChild(0))) header = col.GetChild(0).gameObject;
                    }
                }
                kit.SliderRow = Pick(sliderRow != null ? sliderRow.transform : null, templates);
                kit.Toggle = Pick(toggle != null ? toggle.transform : null, templates);
                kit.Header = Pick(header != null ? header.transform : null, templates);
                if (kit.BigButton == null || kit.SmallButton == null || kit.Header == null || kit.SliderRow == null || kit.Toggle == null)
                {
                    why = $"templates missing (button {kit.BigButton != null}, tab {kit.SmallButton != null}, header {kit.Header != null}, slider {kit.SliderRow != null}, toggle {kit.Toggle != null})";
                    UnityEngine.Object.Destroy(root);
                    return null;
                }
                kit.LabelStyle = kit.SliderRow.GetComponent<TMP_Text>() ?? kit.Header.GetComponent<TMP_Text>();
                kit.FieldSprite = kit.SmallButton.GetComponent<Image>()?.sprite;
                kit.HudStyle = overlay != null ? overlay.GetComponentInChildren<TMP_Text>(true) : null;
                if (kit.HudStyle == null) kit.HudStyle = kit.LabelStyle;

                var pageTitle = Find(p, "Video Settings/Tab Title");
                if (pageTitle != null) pageTitle.SetParent(p, true);
                foreach (var n in new[] { "Controls Page", "Video Settings", "Gameplay Settings" })
                {
                    var t = Find(p, n);
                    if (t != null) UnityEngine.Object.DestroyImmediate(t.gameObject);
                }
                var bar = Find(p, "Tab Selection Hor");
                if (bar != null)
                {
                    for (int i = bar.childCount - 1; i >= 0; i--) UnityEngine.Object.DestroyImmediate(bar.GetChild(i).gameObject);
                    var lg = bar.GetComponent<HorizontalLayoutGroup>();
                    if (lg != null)
                    {
                        lg.spacing = 10f;
                        lg.childAlignment = TextAnchor.MiddleLeft;
                        lg.childControlWidth = lg.childControlHeight = true;
                        lg.childForceExpandWidth = lg.childForceExpandHeight = false;
                        lg.padding = new RectOffset(0, 220, 0, 0);
                    }
                }

                foreach (var go in new[] { pane, overlay, kit.BigButton, kit.SmallButton, kit.Header, kit.SliderRow, kit.Toggle })
                    if (go != null) Strip(go);

                kit.PaneTemplate = UnityEngine.Object.Instantiate(pane, templates.transform, false);
                kit.PaneTemplate.name = "PaneTemplate";
                pane.transform.SetParent(root.transform, false);
                kit.Pane = (RectTransform)pane.transform;
                kit.Pane.anchoredPosition = Vector2.zero;
                kit.Pane.localRotation = Quaternion.identity;
                ApplyScale(kit);
                kit.Title = Find(p, "Overview Titles/Title Text")?.GetComponent<TMP_Text>();
                kit.PageTitle = pageTitle != null ? pageTitle.GetComponent<TMP_Text>() : null;
                kit.Bar = bar as RectTransform;
                kit.Close = Find(p, "Save And Close")?.GetComponent<Button>();
                if (kit.Close != null) { kit.Close.onClick = new Button.ButtonClickedEvent(); SetLabel(kit.Close, "Close"); }

                var content = new GameObject("Content", typeof(RectTransform));
                content.transform.SetParent(p, false);
                kit.Content = (RectTransform)content.transform;
                kit.Content.anchorMin = Vector2.zero;
                kit.Content.anchorMax = Vector2.one;
                kit.Content.offsetMin = new Vector2(46f, 92f);
                kit.Content.offsetMax = new Vector2(-46f, -114f);
                var sep = Find(p, "Seperator Line");
                if (kit.Bar != null) kit.Bar.SetAsLastSibling();
                if (kit.Close != null) kit.Close.transform.SetAsLastSibling();
                if (sep != null) sep.SetAsLastSibling();

                if (overlay != null)
                {
                    overlay.transform.SetParent(root.transform, false);
                    Stretch((RectTransform)overlay.transform);
                    overlay.SetActive(false);
                    kit.Overlay = overlay;
                    kit.OverlayText = overlay.GetComponentInChildren<TMP_Text>(true);
                    if (kit.OverlayText != null) { kit.OverlayText.richText = true; kit.OverlayText.rectTransform.sizeDelta = new Vector2(900f, 200f); }
                }
            }
            catch (Exception e)
            {
                why = "building the window failed: " + e.Message;
                CtLog.Warn("[UI] " + e);
                UnityEngine.Object.Destroy(root);
                return null;
            }
            Kit = kit;
            return kit;
        }

        public static void ApplyScale(GameUiKit kit)
        {
            if (kit?.Pane == null) return;
            if (kit.Source != null)
            {
                float s = kit.Source.localScale.x;
                if (s > 0.2f && s < 3f) kit.SourceScale = s;
            }
            float scale = kit.SourceScale * UiConfig.ScaleValue;
            var room = kit.Canvas.rect.size;
            var size = kit.Pane.rect.size;
            if (size.x > 1f && size.y > 1f && room.x > 1f && room.y > 1f)
                scale = Mathf.Min(scale, room.x * 0.98f / size.x, room.y * 0.98f / size.y);
            var want = Vector3.one * scale;
            if (kit.Pane.localScale != want) kit.Pane.localScale = want;
        }

        private static bool Ours(Transform t) => t.name.StartsWith("CT_", StringComparison.Ordinal);

        private static GameObject Pick(Transform t, GameObject templates)
        {
            if (t == null) return null;
            t.SetParent(templates.transform, false);
            return t.gameObject;
        }

        private static Transform FirstButton(Transform parent)
        {
            if (parent == null) return null;
            var b = parent.GetComponentInChildren<Button>(true);
            return b != null ? b.transform : null;
        }

        public static Transform Find(Transform root, string path) => root == null ? null : root.Find(path);

        private static Transform FindDeep(Transform root, string name)
        {
            foreach (var t in root.GetComponentsInChildren<Transform>(true)) if (t.name == name) return t;
            return null;
        }

        private static void Strip(GameObject go)
        {
            StripGame(go, true, Keep);
            foreach (var g in go.GetComponentsInChildren<CanvasGroup>(true))
            {
                g.alpha = 1f;
                g.interactable = true;
                g.blocksRaycasts = true;
            }
        }

        public static void StripGame(GameObject go, bool eventTriggers, ICollection<string> keep = null)
        {
            var gameAsm = typeof(UI_TabGroup).Assembly;
            foreach (var mb in go.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (mb == null) continue;
                var t = mb.GetType();
                if ((t.Assembly == gameAsm && (keep == null || !keep.Contains(t.Name))) || (eventTriggers && mb is EventTrigger)) UnityEngine.Object.DestroyImmediate(mb);
            }
        }

        public static void Stretch(RectTransform rt)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = rt.offsetMax = Vector2.zero;
        }

        public static GameObject Instance(GameObject template, Transform parent, string name)
        {
            var go = UnityEngine.Object.Instantiate(template, parent, false);
            go.name = "CT_" + name;
            go.SetActive(true);
            return go;
        }

        public static RectTransform Box(Transform parent, bool vertical, float spacing, string name = "Box")
        {
            var go = new GameObject("CT_" + name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            HorizontalOrVerticalLayoutGroup g = vertical ? (HorizontalOrVerticalLayoutGroup)go.AddComponent<VerticalLayoutGroup>() : go.AddComponent<HorizontalLayoutGroup>();
            g.spacing = spacing;
            g.childControlWidth = g.childControlHeight = true;
            g.childForceExpandWidth = g.childForceExpandHeight = false;
            g.childAlignment = vertical ? TextAnchor.UpperLeft : TextAnchor.MiddleLeft;
            return (RectTransform)go.transform;
        }

        public static T Size<T>(T c, float w, float h) where T : Component
        {
            var le = c.GetComponent<LayoutElement>() ?? c.gameObject.AddComponent<LayoutElement>();
            if (w >= 0f) { le.preferredWidth = w; le.minWidth = w; le.flexibleWidth = 0f; }
            else le.flexibleWidth = 1f;
            if (h >= 0f) { le.preferredHeight = h; le.minHeight = h; le.flexibleHeight = 0f; }
            return c;
        }

        public static void Space(Transform parent, float h)
        {
            var go = new GameObject("CT_Space", typeof(RectTransform));
            go.transform.SetParent(parent, false);
            Size(go.transform, 1f, h);
        }

        public static TextMeshProUGUI Text(Transform parent, string s, float size, Color c, TextAlignmentOptions align = TextAlignmentOptions.MidlineLeft)
        {
            var go = new GameObject("CT_Text", typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var t = go.AddComponent<TextMeshProUGUI>();
            var style = Kit.LabelStyle;
            t.font = style.font;
            t.fontSharedMaterial = style.fontSharedMaterial;
            t.fontSize = size;
            t.color = c;
            t.alignment = align;
            t.textWrappingMode = TextWrappingModes.NoWrap;
            t.overflowMode = TextOverflowModes.Ellipsis;
            t.raycastTarget = false;
            t.richText = false;
            t.text = s;
            return t;
        }

        public static TMP_Text Header(Transform parent, string s)
        {
            var go = Instance(Kit.Header, parent, "Header");
            var t = go.GetComponent<TMP_Text>();
            t.text = s;
            t.textWrappingMode = TextWrappingModes.NoWrap;
            Size(t, -1f, 40f);
            return t;
        }

        public static Button Button(Transform parent, bool big, string label, float w, float h, UnityAction onClick)
        {
            var go = Instance(big ? Kit.BigButton : Kit.SmallButton, parent, big ? "Button" : "Tab");
            var b = go.GetComponent<Button>();
            b.onClick = new Button.ButtonClickedEvent();
            if (onClick != null) b.onClick.AddListener(onClick);
            var t = go.GetComponentInChildren<TMP_Text>(true);
            if (t == null)
            {
                t = Text(go.transform, label, big ? 22f : 17f, White, TextAlignmentOptions.Center);
                Stretch(t.rectTransform);
            }
            t.textWrappingMode = TextWrappingModes.NoWrap;
            t.overflowMode = TextOverflowModes.Ellipsis;
            t.enableAutoSizing = true;
            t.fontSizeMax = t.fontSize;
            t.fontSizeMin = Mathf.Max(8f, t.fontSize * 0.5f);
            t.text = label;
            b.image.color = big ? BigClosed : SmallClosed;
            Size(b, w, h);
            return b;
        }

        public static void SetLabel(Button b, string s)
        {
            var t = b != null ? b.GetComponentInChildren<TMP_Text>(true) : null;
            if (t != null && t.text != s) t.text = s;
        }

        public static void Select(Button b, bool selected, bool big)
        {
            if (b == null) return;
            var c = selected ? Open : big ? BigClosed : SmallClosed;
            if (b.image.color != c) b.image.color = c;
        }

        public static TMP_InputField Input(Transform parent, string placeholder, int limit, float w, float h)
        {
            var go = new GameObject("CT_Input", typeof(RectTransform));
            go.SetActive(false);
            go.transform.SetParent(parent, false);
            var img = go.AddComponent<Image>();
            img.sprite = Kit.FieldSprite;
            img.type = Image.Type.Sliced;
            img.pixelsPerUnitMultiplier = 3f;
            img.color = new Color(0.16f, 0.16f, 0.16f, 1f);
            var area = new GameObject("Text Area", typeof(RectTransform), typeof(RectMask2D));
            area.transform.SetParent(go.transform, false);
            var art = (RectTransform)area.transform;
            Stretch(art);
            art.offsetMin = new Vector2(12f, 2f);
            art.offsetMax = new Vector2(-12f, -2f);
            var ph = Text(area.transform, placeholder, 19f, new Color(1f, 1f, 1f, 0.3f));
            Stretch(ph.rectTransform);
            var tx = Text(area.transform, "", 19f, White);
            tx.overflowMode = TextOverflowModes.Overflow;
            Stretch(tx.rectTransform);
            var f = go.AddComponent<TMP_InputField>();
            f.textViewport = art;
            f.textComponent = tx;
            f.placeholder = ph;
            f.characterLimit = limit;
            f.lineType = TMP_InputField.LineType.SingleLine;
            f.targetGraphic = img;
            f.fontAsset = tx.font;
            f.pointSize = 19f;
            f.customCaretColor = true;
            f.caretColor = White;
            f.caretWidth = 2;
            f.selectionColor = new Color(0.7f, 0.12f, 0.12f, 0.7f);
            var cb = f.colors;
            cb.normalColor = Color.white;
            cb.highlightedColor = new Color(1.4f, 1.4f, 1.4f, 1f);
            cb.selectedColor = new Color(1.6f, 1.6f, 1.6f, 1f);
            cb.pressedColor = new Color(1.6f, 1.6f, 1.6f, 1f);
            cb.colorMultiplier = 1.5f;
            f.colors = cb;
            Size(f, w, h);
            go.SetActive(true);
            return f;
        }

        public static Toggle Toggle(Transform parent, string label, float w, UnityAction<bool> changed)
        {
            var holder = new GameObject("CT_ToggleRow", typeof(RectTransform));
            holder.transform.SetParent(parent, false);
            Size(holder.transform, w, 30f);
            var go = Instance(Kit.Toggle, holder.transform, "Toggle");
            var tg = go.GetComponent<Toggle>();
            tg.group = null;
            tg.onValueChanged = new Toggle.ToggleEvent();
            if (changed != null) tg.onValueChanged.AddListener(changed);
            var rt = (RectTransform)go.transform;
            rt.anchorMin = rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0f, 1f);
            rt.sizeDelta = new Vector2(w, 28f);
            rt.anchoredPosition = Vector2.zero;
            var t = go.GetComponentInChildren<TMP_Text>(true);
            if (t != null)
            {
                t.text = label;
                t.textWrappingMode = TextWrappingModes.NoWrap;
                var lr = t.rectTransform;
                float left = lr.anchoredPosition.x - lr.sizeDelta.x * lr.pivot.x;
                float lw = w - 40f;
                lr.sizeDelta = new Vector2(lw, lr.sizeDelta.y);
                lr.anchoredPosition = new Vector2(left + lw * lr.pivot.x, lr.anchoredPosition.y);
            }
            return tg;
        }

        public static SubmitSlider SliderRow(Transform parent, string label, float w, out TMP_Text value)
        {
            var holder = new GameObject("CT_SliderRow", typeof(RectTransform));
            holder.transform.SetParent(parent, false);
            Size(holder.transform, w, 50f);
            var go = Instance(Kit.SliderRow, holder.transform, "Slider");
            var rt = (RectTransform)go.transform;
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.pivot = new Vector2(0f, 1f);
            rt.offsetMin = rt.offsetMax = Vector2.zero;
            var lbl = go.GetComponent<TMP_Text>();
            if (lbl != null) lbl.text = label;
            value = null;
            for (int i = 0; i < go.transform.childCount && value == null; i++) value = go.transform.GetChild(i).GetComponent<TMP_Text>();
            var s = go.GetComponentInChildren<SubmitSlider>(true);
            if (s != null) Prepare(s);
            return s;
        }

        private static void Prepare(SubmitSlider s)
        {
            var ev = s.onValueChanged;
            for (int i = 0; i < ev.GetPersistentEventCount(); i++) ev.SetPersistentListenerState(i, UnityEventCallState.Off);
            var nav = s.navigation;
            nav.mode = Navigation.Mode.None;
            s.navigation = nav;
        }

        public static SubmitSlider Slider(Transform parent, float w)
        {
            var src = Kit.SliderRow.GetComponentInChildren<SubmitSlider>(true);
            var holder = new GameObject("CT_Slider", typeof(RectTransform));
            holder.transform.SetParent(parent, false);
            Size(holder.transform, w, 24f);
            var go = Instance(src.gameObject, holder.transform, "SliderBar");
            var rt = (RectTransform)go.transform;
            float h = Mathf.Max(16f, rt.rect.height);
            rt.anchorMin = new Vector2(0f, 0.5f);
            rt.anchorMax = new Vector2(1f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(0f, h);
            rt.anchoredPosition = Vector2.zero;
            var s = go.GetComponent<SubmitSlider>();
            Prepare(s);
            return s;
        }

        public static ScrollRect ScrollView(Transform parent, float sensitivity, float barWidth, float barGap, out RectTransform viewport)
        {
            var scroll = parent.gameObject.AddComponent<ScrollRect>();
            scroll.horizontal = false;
            scroll.vertical = true;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.scrollSensitivity = sensitivity;
            scroll.inertia = false;
            var go = new GameObject("CT_Viewport", typeof(RectTransform), typeof(RectMask2D), typeof(Image));
            go.transform.SetParent(parent, false);
            viewport = (RectTransform)go.transform;
            Stretch(viewport);
            viewport.offsetMax = new Vector2(-(barWidth + barGap), 0f);
            go.GetComponent<Image>().color = Color.clear;
            scroll.viewport = viewport;
            scroll.verticalScrollbar = Scrollbar(parent, barWidth);
            scroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;
            return scroll;
        }

        private static Scrollbar Scrollbar(Transform parent, float width)
        {
            var go = new GameObject("CT_Scrollbar", typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            var rt = (RectTransform)go.transform;
            rt.anchorMin = new Vector2(1f, 0f);
            rt.anchorMax = Vector2.one;
            rt.pivot = new Vector2(1f, 0.5f);
            rt.sizeDelta = new Vector2(width, 0f);
            rt.anchoredPosition = Vector2.zero;
            go.GetComponent<Image>().color = new Color(0.12f, 0.12f, 0.12f, 1f);
            var area = new GameObject("Sliding Area", typeof(RectTransform));
            area.transform.SetParent(go.transform, false);
            Stretch((RectTransform)area.transform);
            var handle = new GameObject("Handle", typeof(RectTransform), typeof(Image));
            handle.transform.SetParent(area.transform, false);
            Stretch((RectTransform)handle.transform);
            var img = handle.GetComponent<Image>();
            img.color = SmallClosed;
            var sb = go.AddComponent<Scrollbar>();
            sb.handleRect = (RectTransform)handle.transform;
            sb.targetGraphic = img;
            sb.direction = UnityEngine.UI.Scrollbar.Direction.BottomToTop;
            return sb;
        }

        public static void Set(TMP_Text t, string s)
        {
            if (t != null && t.text != s) t.text = s;
        }

        public static void Set(TMP_Text t, string s, Color c)
        {
            if (t == null) return;
            if (t.text != s) t.text = s;
            if (t.color != c) t.color = c;
        }
    }
}
