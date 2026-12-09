using System.Collections.Generic;
using ClimbTogether.Networking;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ClimbTogether.UI
{
    [NetMessage(MsgIds.UiBase + 0, RateLimit = 4)]
    public struct ChatMsg : INetMessage
    {
        public const int MaxBytes = 300;
        public string Text;
        public void Write(BitWriter w) => w.WriteString(Text, MaxBytes);
        public void Read(BitReader r) => Text = r.ReadString(MaxBytes);
    }

    [NetMessage(MsgIds.UiBase + 1, HostOnly = true, RateLimit = 10)]
    public struct SystemNoticeMsg : INetMessage
    {
        public string Text;
        public void Write(BitWriter w) => w.WriteString(Text, ChatMsg.MaxBytes);
        public void Read(BitReader r) => Text = r.ReadString(ChatMsg.MaxBytes);
    }

    public static class ChatFeed
    {
        public const int MaxChars = 160;

        private sealed class Line { public string Who; public string Text; public string Shown; public bool IsSystem; public float Time; }

        private static readonly List<Line> _lines = new List<Line>();
        private const int Keep = 60;

        private static bool _typing;
        private static string _input = "";
        private static int _openedFrame = -1;
        private static RectTransform _root, _box;
        private static readonly List<TMP_Text> _texts = new List<TMP_Text>();
        private static Image _inputBg;
        private static TMP_Text _inputText;
        private static string _shownInput;
        private static bool _shownCaret;
        private const float Width = 560f;

        public static bool IsTyping => _typing;

        public static void System(string text) => Add(null, text, true);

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
            if (peer == null && !ctx.IsLocal) return;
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
            string shown = system ? Hud.NoParse(text) : "<color=#FFD447>" + Hud.NoParse(who) + "</color>  " + Hud.NoParse(text);
            _lines.Add(new Line { Who = who, Text = text, Shown = shown, IsSystem = system, Time = UnityEngine.Time.unscaledTime });
            if (_lines.Count > Keep) _lines.RemoveRange(0, _lines.Count - Keep);
            CtLog.Info(system ? "[Chat] * " + text : $"[Chat] <{who}> {text}");
        }

        internal static void OpenInput()
        {
            if (_typing) return;
            _typing = true;
            _input = "";
            _shownInput = null;
            _openedFrame = UnityEngine.Time.frameCount;
            UiInput.SetChatTyping(true);
        }

        internal static void CloseInput()
        {
            if (!_typing) return;
            _typing = false;
            _input = "";
            UiInput.SetChatTyping(false);
        }

        private static void Submit()
        {
            string text = _input;
            CloseInput();
            Say(text);
        }

        internal static void Say(string text)
        {
            text = UiStyle.Sanitize(text, MaxChars);
            if (text.Length == 0) return;
            if (Net.Active) Net.Send(new ChatMsg { Text = text }, Target.All);
            else System(text);
        }

        private static void ReadKeys()
        {
            if (UnityEngine.Time.frameCount <= _openedFrame) return;
            if (Input.GetKeyDown(KeyCode.Escape)) { CloseInput(); return; }
            bool ctrl = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
            if (ctrl && Input.GetKeyDown(KeyCode.V))
            {
                _input = UiStyle.Sanitize((_input ?? "") + GUIUtility.systemCopyBuffer, MaxChars);
                return;
            }
            foreach (char c in Input.inputString)
            {
                if (c == '\n' || c == '\r') { Submit(); return; }
                if (c == '\b') { if (_input.Length > 0) _input = _input.Substring(0, _input.Length - 1); continue; }
                if (char.IsControl(c) || _input.Length >= MaxChars) continue;
                _input += c;
            }
        }

        internal static void Update()
        {
            if (_typing) ReadKeys();
            if (_root == null)
            {
                if (_lines.Count == 0 && !_typing) return;
                if (!Hud.Ensure()) return;
                Build();
            }
            float now = UnityEngine.Time.unscaledTime;
            float fade = UiConfig.ChatFadeValue;
            int max = Mathf.Min(UiConfig.ChatLinesValue, _texts.Count);
            int shown = 0;
            for (int i = _lines.Count - 1; i >= 0 && shown < max; i--)
            {
                var l = _lines[i];
                float a = 1f;
                if (!_typing && fade > 0f)
                {
                    float age = now - l.Time;
                    if (age > fade + 1.5f) break;
                    if (age > fade) a = 1f - (age - fade) / 1.5f;
                }
                var t = _texts[shown++];
                if (t.text != l.Shown) t.text = l.Shown;
                var c = l.IsSystem ? new Color(0.75f, 0.75f, 0.75f, a) : new Color(1f, 1f, 1f, a);
                if (t.color != c) t.color = c;
                Hud.Show(t, true);
                t.transform.SetSiblingIndex(_texts.Count - shown);
            }
            for (int i = shown; i < _texts.Count; i++) Hud.Show(_texts[i], false);
            Hud.Show(_inputBg, _typing);
            if (_typing)
            {
                bool caret = ((int)(now * 2f) & 1) == 0;
                if (!ReferenceEquals(_input, _shownInput) || caret != _shownCaret)
                {
                    _shownInput = _input; _shownCaret = caret;
                    string s = _input.Length == 0 && !caret ? "" : Hud.NoParse(_input) + (caret ? "_" : "");
                    if (_inputText.text != s) _inputText.text = s;
                }
            }
        }

        private static void Build()
        {
            _root = Hud.Node(Hud.Root, "Chat", Vector2.zero, Vector2.zero, new Vector2(20f, 110f), new Vector2(Width, 360f));
            _inputBg = Hud.Band(_root, 0.7f);
            _inputBg.name = "CT_ChatInput";
            _inputBg.rectTransform.anchorMin = Vector2.zero;
            _inputBg.rectTransform.anchorMax = new Vector2(1f, 0f);
            _inputBg.rectTransform.pivot = Vector2.zero;
            _inputBg.rectTransform.sizeDelta = new Vector2(0f, 32f);
            _inputBg.rectTransform.anchoredPosition = Vector2.zero;
            _inputText = Hud.Text(_inputBg.transform, 19f, GameUi.White, TextAlignmentOptions.MidlineLeft, false);
            GameUi.Stretch(_inputText.rectTransform);
            _inputText.rectTransform.offsetMin = new Vector2(12f, 0f);
            _inputText.rectTransform.offsetMax = new Vector2(-12f, 0f);
            _inputText.overflowMode = TextOverflowModes.Masking;
            _inputBg.gameObject.SetActive(false);

            _box = Hud.Node(_root, "Lines", Vector2.zero, Vector2.zero, new Vector2(0f, 40f), new Vector2(Width, 320f));
            var lg = _box.gameObject.AddComponent<VerticalLayoutGroup>();
            lg.spacing = 2f;
            lg.childAlignment = TextAnchor.LowerLeft;
            lg.childControlWidth = lg.childControlHeight = true;
            lg.childForceExpandWidth = true;
            lg.childForceExpandHeight = false;
            _texts.Clear();
            for (int i = 0; i < 30; i++)
            {
                var t = Hud.Text(_box, 19f, GameUi.White, TextAlignmentOptions.BottomLeft);
                t.textWrappingMode = TextWrappingModes.Normal;
                t.gameObject.SetActive(false);
                _texts.Add(t);
            }
        }
    }
}
