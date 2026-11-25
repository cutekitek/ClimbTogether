using UnityEngine;

namespace ClimbTogether.UI
{
    /// <summary>
    /// IMGUI look: near-black panels, thin light borders, monospace text (close to the game's terminal style).
    /// All drawing happens in a virtual 1080p-high space scaled to the real screen.
    /// </summary>
    internal static class UiStyle
    {
        public static readonly Color Bg = new Color(0.04f, 0.04f, 0.045f, 0.94f);
        public static readonly Color BgLight = new Color(0.10f, 0.10f, 0.11f, 0.95f);
        public static readonly Color Border = new Color(0.75f, 0.75f, 0.72f, 0.9f);
        public static readonly Color Text = new Color(0.86f, 0.86f, 0.82f, 1f);
        public static readonly Color Dim = new Color(0.55f, 0.55f, 0.52f, 1f);
        public static readonly Color Accent = new Color(1f, 0.78f, 0.25f, 1f);
        public static readonly Color Good = new Color(0.45f, 0.9f, 0.45f, 1f);
        public static readonly Color Bad = new Color(1f, 0.32f, 0.28f, 1f);

        public static GUIStyle Window, Label, Small, Header, Title, Button, Field, Box, Warn, ChatLine, ToastBox;
        public static Texture2D TexBg, TexBgLight, TexBorder, TexHover, TexActive, TexWhite;

        private static Font _font;
        private static bool _built;

        /// <summary>Virtual screen size in GUI units after <see cref="Begin"/>.</summary>
        public static float Width { get; private set; }
        public static float Height { get; private set; }
        public static float Scale { get; private set; } = 1f;

        /// <summary>Call at the top of OnGUI: builds styles once and sets the scale matrix.</summary>
        public static void Begin()
        {
            if (!_built) Build();
            Scale = Mathf.Max(0.5f, Screen.height / 1080f) * UiConfig.ScaleValue;
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(Scale, Scale, 1f));
            Width = Screen.width / Scale;
            Height = Screen.height / Scale;
        }

        public static void End() => GUI.matrix = Matrix4x4.identity;

        private static Texture2D Tex(Color c)
        {
            var t = new Texture2D(1, 1, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
            t.SetPixel(0, 0, c);
            t.Apply();
            return t;
        }

        /// <summary>9-sliceable texture: 1 px border of <paramref name="border"/> around <paramref name="fill"/>.</summary>
        private static Texture2D Framed(Color fill, Color border)
        {
            var t = new Texture2D(4, 4, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point };
            for (int y = 0; y < 4; y++)
                for (int x = 0; x < 4; x++)
                    t.SetPixel(x, y, x == 0 || y == 0 || x == 3 || y == 3 ? border : fill);
            t.Apply();
            return t;
        }

        private static void Build()
        {
            _built = true;
            try { _font = Font.CreateDynamicFontFromOSFont(new[] { "Consolas", "Lucida Console", "Courier New" }, 15); }
            catch { _font = null; }

            TexWhite = Tex(Color.white);
            TexBg = Framed(Bg, Border);
            TexBgLight = Framed(BgLight, new Color(0.4f, 0.4f, 0.4f, 1f));
            TexBorder = Tex(Border);
            TexHover = Framed(new Color(0.22f, 0.22f, 0.22f, 1f), Text);
            TexActive = Framed(new Color(0.85f, 0.85f, 0.8f, 1f), Text);

            var off = new RectOffset(1, 1, 1, 1);

            Label = new GUIStyle(GUI.skin.label) { font = _font, fontSize = 15, richText = false, wordWrap = false };
            Label.normal.textColor = Text;
            Small = new GUIStyle(Label) { fontSize = 13 };
            Small.normal.textColor = Dim;
            Header = new GUIStyle(Label) { fontSize = 15, fontStyle = FontStyle.Bold };
            Header.normal.textColor = Accent;
            Title = new GUIStyle(Label) { fontSize = 20, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleLeft };
            Title.normal.textColor = Text;
            Warn = new GUIStyle(Label) { wordWrap = true, fontStyle = FontStyle.Bold };
            Warn.normal.textColor = Bad;

            Window = new GUIStyle(GUI.skin.box) { padding = new RectOffset(14, 14, 10, 12), border = off };
            Window.normal.background = TexBg;
            Box = new GUIStyle(GUI.skin.box) { padding = new RectOffset(8, 8, 6, 6), border = off, font = _font, fontSize = 14, alignment = TextAnchor.UpperLeft, richText = false };
            Box.normal.background = TexBgLight;
            Box.normal.textColor = Text;

            Button = new GUIStyle(GUI.skin.button) { font = _font, fontSize = 15, border = off, padding = new RectOffset(10, 10, 5, 5), richText = false };
            Button.normal.background = TexBgLight; Button.normal.textColor = Text;
            Button.hover.background = TexHover; Button.hover.textColor = Color.white;
            Button.active.background = TexActive; Button.active.textColor = Color.black;
            Button.focused.background = TexBgLight; Button.focused.textColor = Text;

            Field = new GUIStyle(GUI.skin.textField) { font = _font, fontSize = 15, border = off, padding = new RectOffset(6, 6, 4, 4), richText = false };
            Field.normal.background = TexBgLight; Field.normal.textColor = Text;
            Field.hover.background = TexBgLight; Field.hover.textColor = Text;
            Field.focused.background = TexHover; Field.focused.textColor = Color.white;
            Field.active.background = TexHover; Field.active.textColor = Color.white;

            ChatLine = new GUIStyle(Label) { fontSize = 15, wordWrap = true };
            ToastBox = new GUIStyle(Box) { alignment = TextAnchor.MiddleCenter, fontSize = 15, wordWrap = true, padding = new RectOffset(12, 12, 6, 6) };
            ToastBox.normal.background = TexBg;
        }

        /// <summary>Label with an explicit colour (styles are shared, so the colour is restored).</summary>
        public static void ColorLabel(string text, Color c, GUIStyle style = null, params GUILayoutOption[] opts)
        {
            var s = style ?? Label;
            var old = s.normal.textColor;
            s.normal.textColor = c;
            GUILayout.Label(text, s, opts);
            s.normal.textColor = old;
        }

        /// <summary>Text drawn with a 1 px dark shadow (readable over the 3D world).</summary>
        public static void ShadowLabel(Rect r, string text, GUIStyle s, Color c)
        {
            var old = s.normal.textColor;
            s.normal.textColor = new Color(0f, 0f, 0f, c.a * 0.85f);
            GUI.Label(new Rect(r.x + 1, r.y + 1, r.width, r.height), text, s);
            s.normal.textColor = c;
            GUI.Label(r, text, s);
            s.normal.textColor = old;
        }

        /// <summary>Strips characters that could break layout (control chars) and clamps the length.</summary>
        public static string Sanitize(string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            var sb = new System.Text.StringBuilder(Mathf.Min(s.Length, max));
            foreach (char ch in s)
            {
                if (sb.Length >= max) break;
                if (char.IsControl(ch)) continue;
                sb.Append(ch);
            }
            return sb.ToString().Trim();
        }
    }
}
