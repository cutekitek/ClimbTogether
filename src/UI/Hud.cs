using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ClimbTogether.UI
{
    internal static class Hud
    {
        public static RectTransform Root { get; private set; }
        private static CanvasScaler _scaler;
        private static readonly Dictionary<Texture2D, Sprite> _sprites = new Dictionary<Texture2D, Sprite>();

        public static float W => Root != null ? Root.rect.width : 1280f;
        public static float H => Root != null ? Root.rect.height : 720f;

        public static bool Ensure()
        {
            if (Root != null)
            {
                float s = UiConfig.ScaleValue;
                var want = new Vector2(1280f, 720f) / s;
                if (_scaler.referenceResolution != want) _scaler.referenceResolution = want;
                return true;
            }
            if (GameUi.EnsureKit() == null) return false;
            var go = new GameObject("ClimbTogether.Hud", typeof(RectTransform));
            UnityEngine.Object.DontDestroyOnLoad(go);
            var canvas = go.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 400;
            _scaler = go.AddComponent<CanvasScaler>();
            _scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            _scaler.referenceResolution = new Vector2(1280f, 720f) / UiConfig.ScaleValue;
            _scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            _scaler.matchWidthOrHeight = 1f;
            go.AddComponent<GraphicRaycaster>();
            Root = (RectTransform)go.transform;
            return true;
        }

        public static RectTransform Node(Transform parent, string name, Vector2 anchor, Vector2 pivot, Vector2 pos, Vector2 size)
        {
            var go = new GameObject("CT_" + name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var rt = (RectTransform)go.transform;
            rt.anchorMin = rt.anchorMax = anchor;
            rt.pivot = pivot;
            rt.anchoredPosition = pos;
            rt.sizeDelta = size;
            return rt;
        }

        public static Image Image(Transform parent, Sprite sprite, Color c, string name = "Image")
        {
            var go = new GameObject("CT_" + name, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
            go.transform.SetParent(parent, false);
            var img = go.GetComponent<Image>();
            img.sprite = sprite;
            img.color = c;
            img.raycastTarget = false;
            return img;
        }

        public static Image Band(Transform parent, float alpha)
        {
            var img = Image(parent, GameUi.Kit?.FieldSprite, new Color(0f, 0f, 0f, alpha), "Band");
            img.type = UnityEngine.UI.Image.Type.Sliced;
            img.pixelsPerUnitMultiplier = 4f;
            GameUi.Stretch(img.rectTransform);
            return img;
        }

        public static TextMeshProUGUI Text(Transform parent, float size, Color c, TextAlignmentOptions align, bool outline = true)
        {
            var go = new GameObject("CT_Text", typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var t = go.AddComponent<TextMeshProUGUI>();
            var style = GameUi.Kit.HudStyle;
            t.font = style.font;
            t.fontSharedMaterial = style.fontSharedMaterial;
            t.fontSize = size;
            t.color = c;
            t.alignment = align;
            t.textWrappingMode = TextWrappingModes.NoWrap;
            t.overflowMode = TextOverflowModes.Overflow;
            t.raycastTarget = false;
            t.richText = true;
            if (outline)
            {
                t.outlineWidth = 0.18f;
                t.outlineColor = new Color32(0, 0, 0, 220);
            }
            return t;
        }

        public static Sprite Sprite(Texture2D t)
        {
            if (t == null) return null;
            if (_sprites.TryGetValue(t, out var s) && s != null) return s;
            s = UnityEngine.Sprite.Create(t, new Rect(0, 0, t.width, t.height), new Vector2(0.5f, 0.5f), 100f);
            s.hideFlags = HideFlags.HideAndDontSave;
            _sprites[t] = s;
            return s;
        }

        public static Vector2 FromScreen(Vector3 sp) => new Vector2(sp.x / Screen.width * W, sp.y / Screen.height * H);

        public static Vector2 FromViewport(Vector3 vp) => new Vector2(vp.x * W, vp.y * H);

        public static void Show(Component c, bool on)
        {
            if (c != null && c.gameObject.activeSelf != on) c.gameObject.SetActive(on);
        }

        public static void Show(GameObject g, bool on)
        {
            if (g != null && g.activeSelf != on) g.SetActive(on);
        }

        public static string NoParse(string s) => string.IsNullOrEmpty(s) ? "" : "<noparse>" + s.Replace("</noparse>", "") + "</noparse>";

        public static Texture2D Shape(Func<float, float, float> coverage, int size = 64)
        {
            var t = new Texture2D(size, size, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            var px = new Color32[size * size];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float a = 0f;
                    for (int sy = 0; sy < 4; sy++)
                        for (int sx = 0; sx < 4; sx++)
                            a += coverage((x + (sx + 0.5f) / 4f) / size * 2f - 1f, (y + (sy + 0.5f) / 4f) / size * 2f - 1f);
                    px[y * size + x] = new Color32(255, 255, 255, (byte)Mathf.Clamp(a / 16f * 255f, 0f, 255f));
                }
            t.SetPixels32(px);
            t.Apply();
            return t;
        }
    }
}
