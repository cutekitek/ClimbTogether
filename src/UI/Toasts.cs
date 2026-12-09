using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ClimbTogether.UI
{
    public enum ToastKind { Info, Success, Error, Alert }

    public static class Toasts
    {
        private sealed class Toast { public string Text, Shown; public ToastKind Kind; public float Until; public float Born; }

        private sealed class View
        {
            public RectTransform Root;
            public CanvasGroup Group;
            public TMP_Text Text;
        }

        private const int MaxToasts = 5;
        private const float Width = 560f;
        private static readonly List<Toast> _toasts = new List<Toast>();
        private static readonly List<View> _views = new List<View>();
        private static RectTransform _stack;

        public static void Show(string text, ToastKind kind = ToastKind.Info, float seconds = -1f)
        {
            text = UiStyle.Sanitize(text, 200);
            if (text.Length == 0) return;
            float now = Time.unscaledTime;
            foreach (var t in _toasts)
                if (t.Text == text && t.Kind == kind) { t.Until = now + (seconds > 0 ? seconds : UiConfig.ToastSecondsValue); return; }
            _toasts.Add(new Toast { Text = text, Shown = Hud.NoParse(text), Kind = kind, Born = now, Until = now + (seconds > 0 ? seconds : UiConfig.ToastSecondsValue) });
            while (_toasts.Count > MaxToasts) _toasts.RemoveAt(0);
            if (kind == ToastKind.Error) CtLog.Warn("[UI] " + text); else CtLog.Debug("[UI] toast: " + text);
        }

        public static void Error(string text) => Show(text, ToastKind.Error, UiConfig.ToastSecondsValue * 1.75f);

        internal static void Update()
        {
            float now = Time.unscaledTime;
            for (int i = _toasts.Count - 1; i >= 0; i--) if (now >= _toasts[i].Until) _toasts.RemoveAt(i);
            if (_stack == null)
            {
                if (_toasts.Count == 0 || !Hud.Ensure()) return;
                Build();
            }
            for (int i = 0; i < _views.Count; i++)
            {
                var v = _views[i];
                if (i >= _toasts.Count) { Hud.Show(v.Root, false); continue; }
                var t = _toasts[i];
                Hud.Show(v.Root, true);
                string s = t.Shown;
                if (v.Text.text != s)
                {
                    v.Text.text = s;
                    float h = Mathf.Max(34f, v.Text.GetPreferredValues(s, Width - 32f, 0f).y + 14f);
                    v.Root.GetComponent<LayoutElement>().preferredHeight = h;
                }
                var c = t.Kind == ToastKind.Error || t.Kind == ToastKind.Alert ? GameUi.Bad : t.Kind == ToastKind.Success ? GameUi.Good : GameUi.White;
                if (v.Text.color != c) v.Text.color = c;
                v.Group.alpha = Mathf.Clamp01((t.Until - now) / 0.5f) * Mathf.Clamp01((now - t.Born) / 0.15f + 0.2f);
            }
        }

        private static void Build()
        {
            _stack = Hud.Node(Hud.Root, "Toasts", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -22f), new Vector2(Width, 400f));
            var lg = _stack.gameObject.AddComponent<VerticalLayoutGroup>();
            lg.spacing = 6f;
            lg.childAlignment = TextAnchor.UpperCenter;
            lg.childControlWidth = lg.childControlHeight = true;
            lg.childForceExpandWidth = true;
            lg.childForceExpandHeight = false;
            _views.Clear();
            for (int i = 0; i < MaxToasts; i++)
            {
                var root = Hud.Node(_stack, "Toast", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), Vector2.zero, new Vector2(Width, 34f));
                root.gameObject.AddComponent<LayoutElement>().preferredHeight = 34f;
                var g = root.gameObject.AddComponent<CanvasGroup>();
                g.blocksRaycasts = false;
                g.interactable = false;
                Hud.Band(root, 0.72f);
                var t = Hud.Text(root, 20f, GameUi.White, TextAlignmentOptions.Center);
                t.textWrappingMode = TextWrappingModes.Normal;
                GameUi.Stretch(t.rectTransform);
                t.rectTransform.offsetMin = new Vector2(16f, 4f);
                t.rectTransform.offsetMax = new Vector2(-16f, -4f);
                root.gameObject.SetActive(false);
                _views.Add(new View { Root = root, Group = g, Text = t });
            }
        }
    }
}
