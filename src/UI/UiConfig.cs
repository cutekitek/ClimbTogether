using BepInEx.Configuration;
using UnityEngine;

namespace ClimbTogether.UI
{
    /// <summary>UI-only settings (section "UI"). The menu key and overlay default live in <see cref="CtConfig"/>.</summary>
    public static class UiConfig
    {
        public static ConfigEntry<KeyCode> ChatKey;
        public static ConfigEntry<KeyCode> OverlayKey;
        public static ConfigEntry<int> ChatLines;
        public static ConfigEntry<float> ChatFadeSeconds;
        public static ConfigEntry<float> ToastSeconds;
        public static ConfigEntry<bool> InjectMenuButtons;
        public static ConfigEntry<float> UiScale;

        private static bool _bound;

        public static void Bind(ConfigFile cfg)
        {
            if (_bound || cfg == null) return;
            _bound = true;
            ChatKey = cfg.Bind("UI", "ChatKey", KeyCode.T, "Opens the chat input line (only while in a multiplayer session).");
            OverlayKey = cfg.Bind("UI", "OverlayKey", KeyCode.F8, "Toggles the network stats overlay.");
            ChatLines = cfg.Bind("UI", "ChatLines", 8, new ConfigDescription("Chat lines shown in the corner.", new AcceptableValueRange<int>(1, 30)));
            ChatFadeSeconds = cfg.Bind("UI", "ChatFadeSeconds", 12f, "Seconds before a chat line fades out (0 = never).");
            ToastSeconds = cfg.Bind("UI", "ToastSeconds", 4f, "Seconds a notification stays on screen.");
            InjectMenuButtons = cfg.Bind("UI", "InjectMenuButtons", true, "Add a MULTIPLAYER button to the main menu and the pause menu.");
            UiScale = cfg.Bind("UI", "UiScale", 1f, new ConfigDescription("Extra scale factor for the mod's UI (on top of resolution scaling).", new AcceptableValueRange<float>(0.5f, 3f)));
        }

        // Safe accessors: the UI keeps working with defaults if binding failed.
        public static KeyCode ChatKeyValue => ChatKey?.Value ?? KeyCode.T;
        public static KeyCode OverlayKeyValue => OverlayKey?.Value ?? KeyCode.F8;
        public static int ChatLinesValue => ChatLines?.Value ?? 8;
        public static float ChatFadeValue => ChatFadeSeconds?.Value ?? 12f;
        public static float ToastSecondsValue => ToastSeconds?.Value ?? 4f;
        public static bool InjectValue => InjectMenuButtons?.Value ?? true;
        public static float ScaleValue => Mathf.Clamp(UiScale?.Value ?? 1f, 0.5f, 3f);
    }
}
