using System.Collections.Generic;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.UI
{
    /// <summary>Player chat line (client→all is relayed by the host). Sender comes from the context, never the payload.</summary>
    [NetMessage(MsgIds.UiBase + 0, RateLimit = 4)]
    public struct ChatMsg : INetMessage
    {
        public const int MaxBytes = 300;
        public string Text;
        public void Write(BitWriter w) => w.WriteString(Text, MaxBytes);
        public void Read(BitReader r) => Text = r.ReadString(MaxBytes);
    }

    /// <summary>Host-only notice shown as a system line on every peer (e.g. "everyone is dead").</summary>
    [NetMessage(MsgIds.UiBase + 1, HostOnly = true, RateLimit = 10)]
    public struct SystemNoticeMsg : INetMessage
    {
        public string Text;
        public void Write(BitWriter w) => w.WriteString(Text, ChatMsg.MaxBytes);
        public void Read(BitReader r) => Text = r.ReadString(ChatMsg.MaxBytes);
    }

    /// <summary>
    /// Chat log + one-line input. Other modules post local notices with <see cref="System"/> ("X died", "X respawned");
    /// the host can post a notice to everyone with <see cref="BroadcastSystem"/>.
    /// </summary>
    public static class ChatFeed
    {
        public const int MaxChars = 160;

        private sealed class Line { public string Who; public string Text; public bool IsSystem; public float Time; }

        private static readonly List<Line> _lines = new List<Line>();
        private const int Keep = 60;

        private static bool _typing;
        private static string _input = "";
        private static int _openedFrame = -1;
        private const string FieldName = "ct_chat_input";

        public static bool IsTyping => _typing;

        /// <summary>Local system notice (not sent). Safe to call any time, from any module, offline too.</summary>
        public static void System(string text) => Add(null, text, true);

        /// <summary>Host: show a system notice on every peer (including this one). Offline: shown locally.</summary>
        public static void BroadcastSystem(string text)
        {
            text = UiStyle.Sanitize(text, MaxChars * 2);
            if (text.Length == 0) return;
            if (Net.IsHost) Net.Send(new SystemNoticeMsg { Text = text }, Target.All);
            else if (!Net.Active) System(text);
        }

        internal static void Init()
        {
            Net.On<ChatMsg>(OnChat);
            Net.On<SystemNoticeMsg>(OnNotice);
        }

        private static void OnChat(ChatMsg m, MessageContext ctx)
        {
            var peer = Net.GetPeer(ctx.Sender);
            if (peer == null && !ctx.IsLocal) return; // unknown sender: drop
            string who = UiStyle.Sanitize(peer?.Name, 24);
            if (who.Length == 0) who = "Player " + ctx.Sender;
            Add(who, m.Text, false);
        }

        private static void OnNotice(SystemNoticeMsg m, MessageContext ctx)
        {
            if (!ctx.FromHost) return;
            Add(null, m.Text, true);
        }

        private static void Add(string who, string text, bool system)
        {
            text = UiStyle.Sanitize(text, system ? MaxChars * 2 : MaxChars);
            if (text.Length == 0) return;
            _lines.Add(new Line { Who = who, Text = text, IsSystem = system, Time = UnityEngine.Time.unscaledTime });
            if (_lines.Count > Keep) _lines.RemoveRange(0, _lines.Count - Keep);
            CtLog.Info(system ? "[Chat] * " + text : $"[Chat] <{who}> {text}");
        }

        internal static void Clear() => _lines.Clear();

        // ---------------------------------------------------------------- input

        internal static void OpenInput()
        {
            if (_typing) return;
            _typing = true;
            _input = "";
            _openedFrame = UnityEngine.Time.frameCount;
            UiInput.SetChatTyping(true);
        }

        internal static void CloseInput()
        {
            if (!_typing) return;
            _typing = false;
            _input = "";
            UiInput.SetChatTyping(false);
            GUIUtility.keyboardControl = 0;
        }

        private static void Submit()
        {
            string text = UiStyle.Sanitize(_input, MaxChars);
            CloseInput();
            if (text.Length == 0) return;
            if (Net.Active) Net.Send(new ChatMsg { Text = text }, Target.All);
            else System("(not in a session) " + text);
        }

        // ---------------------------------------------------------------- drawing

        internal static void Draw()
        {
            float w = Mathf.Min(620f, UiStyle.Width * 0.45f);
            float x = 18f;
            float bottom = UiStyle.Height - 150f; // keep clear of the game's bottom-left HUD
            float now = UnityEngine.Time.unscaledTime;
            float fade = UiConfig.ChatFadeValue;
            var style = UiStyle.ChatLine;

            if (_typing) DrawInput(new Rect(x, bottom - 32f, w, 30f));
            float y = bottom - (_typing ? 40f : 0f);

            int shown = 0, max = UiConfig.ChatLinesValue;
            for (int i = _lines.Count - 1; i >= 0 && shown < max; i--, shown++)
            {
                var l = _lines[i];
                float a = 1f;
                if (!_typing && fade > 0f)
                {
                    float age = now - l.Time;
                    if (age > fade + 1.5f) break;
                    if (age > fade) a = 1f - (age - fade) / 1.5f;
                }
                string text = l.IsSystem ? "* " + l.Text : l.Who + ": " + l.Text;
                float h = style.CalcHeight(new GUIContent(text), w);
                y -= h;
                var c = l.IsSystem ? UiStyle.Accent : UiStyle.Text;
                c.a = a;
                if (_typing)
                {
                    var oldC = GUI.color; GUI.color = new Color(0, 0, 0, 0.45f);
                    GUI.DrawTexture(new Rect(x - 4, y, w + 8, h), UiStyle.TexWhite);
                    GUI.color = oldC;
                }
                UiStyle.ShadowLabel(new Rect(x, y, w, h), text, style, c);
                y -= 2f;
            }
        }

        private static void DrawInput(Rect r)
        {
            var e = Event.current;
            // Swallow the character produced by the key that opened the chat (same frame).
            if (UnityEngine.Time.frameCount <= _openedFrame + 1 && e.type == EventType.KeyDown && e.character != '\0' && string.IsNullOrEmpty(_input))
            {
                e.Use();
                _openedFrame = -1;
            }
            if (e.type == EventType.KeyDown)
            {
                if (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter || e.character == '\n')
                { e.Use(); Submit(); return; }
                if (e.keyCode == KeyCode.Escape)
                { e.Use(); CloseInput(); return; }
            }
            GUI.Label(new Rect(r.x, r.y - 20f, r.width, 20f), "Say (Enter = send, Esc = cancel):", UiStyle.Small);
            GUI.SetNextControlName(FieldName);
            _input = GUI.TextField(r, _input ?? "", MaxChars, UiStyle.Field);
            if (GUI.GetNameOfFocusedControl() != FieldName) GUI.FocusControl(FieldName);
        }
    }
}
