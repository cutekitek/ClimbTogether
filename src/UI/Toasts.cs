using System.Collections.Generic;
using UnityEngine;

namespace ClimbTogether.UI
{
    /// <summary>Alert = red text without the warning log (e.g. "Alex died").</summary>
    public enum ToastKind { Info, Success, Error, Alert }

    /// <summary>Short notifications stacked at the top centre of the screen. Callable from any module.</summary>
    public static class Toasts
    {
        private sealed class Toast { public string Text; public ToastKind Kind; public float Until; public float Born; }

        private const int MaxToasts = 5;
        private static readonly List<Toast> _toasts = new List<Toast>();

        public static void Show(string text, ToastKind kind = ToastKind.Info, float seconds = -1f)
        {
            text = UiStyle.Sanitize(text, 200);
            if (text.Length == 0) return;
            float now = Time.unscaledTime;
            // Collapse an identical toast that is still visible instead of stacking duplicates.
            foreach (var t in _toasts)
                if (t.Text == text && t.Kind == kind) { t.Until = now + (seconds > 0 ? seconds : UiConfig.ToastSecondsValue); return; }
            _toasts.Add(new Toast { Text = text, Kind = kind, Born = now, Until = now + (seconds > 0 ? seconds : UiConfig.ToastSecondsValue) });
            while (_toasts.Count > MaxToasts) _toasts.RemoveAt(0);
            if (kind == ToastKind.Error) CtLog.Warn("[UI] " + text); else CtLog.Debug("[UI] toast: " + text);
        }

        public static void Error(string text) => Show(text, ToastKind.Error, UiConfig.ToastSecondsValue * 1.75f);

        internal static void Draw()
        {
            if (_toasts.Count == 0) return;
            float now = Time.unscaledTime;
            _toasts.RemoveAll(t => now >= t.Until);
            float w = 560f, y = 24f;
            var style = UiStyle.ToastBox;
            foreach (var t in _toasts)
            {
                float h = Mathf.Max(34f, style.CalcHeight(new GUIContent(t.Text), w));
                float a = Mathf.Clamp01((t.Until - now) / 0.5f) * Mathf.Clamp01((now - t.Born) / 0.15f + 0.2f);
                var r = new Rect((UiStyle.Width - w) * 0.5f, y, w, h);
                var oldC = GUI.color;
                GUI.color = new Color(1f, 1f, 1f, a);
                var oldText = style.normal.textColor;
                style.normal.textColor = t.Kind == ToastKind.Error || t.Kind == ToastKind.Alert ? UiStyle.Bad : t.Kind == ToastKind.Success ? UiStyle.Good : UiStyle.Text;
                GUI.Box(r, t.Text, style);
                style.normal.textColor = oldText;
                GUI.color = oldC;
                y += h + 6f;
            }
        }
    }
}
