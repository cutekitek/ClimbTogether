using System;

namespace ClimbTogether
{
    public enum NoticeKind { Info, Alert, Error }

    public static class Notices
    {
        public static Action<string, NoticeKind> ToastSink;
        public static Action<string> ChatSink;
        public static Action<string> BroadcastSink;
        public static Func<UnityEngine.KeyCode, bool> HotkeyDownSink;
        public static Func<bool> HotkeysBlockedSink;

        public static void Toast(string text, NoticeKind kind = NoticeKind.Info) => ToastSink?.Invoke(text, kind);
        public static void Chat(string text) => ChatSink?.Invoke(text);
        public static void Broadcast(string text) => BroadcastSink?.Invoke(text);
        public static bool HotkeyDown(UnityEngine.KeyCode k) => HotkeyDownSink != null && HotkeyDownSink(k);
        public static bool HotkeysBlocked => HotkeysBlockedSink != null && HotkeysBlockedSink();
    }
}
