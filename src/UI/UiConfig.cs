using BepInEx.Configuration;
using UnityEngine;

namespace ClimbTogether.UI
{
    public static class UiConfig
    {
        public static ConfigEntry<KeyCode> ChatKey;
        public static ConfigEntry<KeyCode> OverlayKey;
        public static ConfigEntry<int> ChatLines;
        public static ConfigEntry<float> ChatFadeSeconds;
        public static ConfigEntry<float> ToastSeconds;
        public static ConfigEntry<bool> InjectMenuButtons;
        public static ConfigEntry<float> UiScale;
        public static ConfigEntry<KeyCode> PingKey;
        public static ConfigEntry<float> PingSeconds;
        public static ConfigEntry<int> PingMaxPerPlayer;
        public static ConfigEntry<float> PingRange;
        public static ConfigEntry<float> PingVolume;
        public static ConfigEntry<bool> DeathToasts;

        private static bool _bound;

        public static void Bind()
        {
            if (_bound || Plugin.Instance == null) return;
            _bound = true;
            ChatKey = ConfigKeys.Bind(ConfigKeys.Keys, "ChatKey", KeyCode.T, "Opens the chat input line (only while in a multiplayer session).");
            OverlayKey = ConfigKeys.Bind(ConfigKeys.Keys, "OverlayKey", KeyCode.F8, "Toggles the network stats overlay.");
            ChatLines = ConfigKeys.Bind(ConfigKeys.Ui, "ChatLines", 8, new ConfigDescription("Chat lines shown in the corner.", new AcceptableValueRange<int>(1, 30)));
            ChatFadeSeconds = ConfigKeys.Bind(ConfigKeys.Ui, "ChatFadeSeconds", 12f, "Seconds before a chat line fades out (0 = never).");
            ToastSeconds = ConfigKeys.Bind(ConfigKeys.Ui, "ToastSeconds", 4f, "Seconds a notification stays on screen.");
            InjectMenuButtons = ConfigKeys.Bind(ConfigKeys.Ui, "InjectMenuButtons", true, "Add a MULTIPLAYER button to the main menu and the pause menu.");
            PingKey = ConfigKeys.Bind(ConfigKeys.Keys, "PingKey", KeyCode.V, "Places a ping where you look (seen by every player). Default V (free in the vanilla bindings). Mouse2 = middle mouse button, but the game also binds it to swap hands (Hand-Swap alt). None = off.");
            PingSeconds = ConfigKeys.Bind(ConfigKeys.Ui, "PingSeconds", 8f, new ConfigDescription("Seconds a ping stays visible.", new AcceptableValueRange<float>(1f, 60f)));
            PingMaxPerPlayer = ConfigKeys.Bind(ConfigKeys.Ui, "PingMaxPerPlayer", 3, new ConfigDescription("Active pings per player; a new ping replaces that player's oldest.", new AcceptableValueRange<int>(1, 10)));
            PingRange = ConfigKeys.Bind(ConfigKeys.Ui, "PingRange", 300f, new ConfigDescription("Maximum ping distance (metres).", new AcceptableValueRange<float>(10f, 2000f)));
            PingVolume = ConfigKeys.Bind(ConfigKeys.Ui, "PingVolume", 0.3f, new ConfigDescription("Volume of the short ping blip (0 = silent). Never plays with -ct-quiet.", new AcceptableValueRange<float>(0f, 1f)));
            DeathToasts = ConfigKeys.Bind(ConfigKeys.Ui, "DeathToasts", true, "Show a notification when another player dies (the chat line is always written).");
            UiScale = ConfigKeys.Bind(ConfigKeys.Ui, "UiScale", 1f, new ConfigDescription("Extra scale factor for the mod's UI (on top of resolution scaling).", new AcceptableValueRange<float>(0.5f, 3f)));
        }

        public static KeyCode ChatKeyValue => ChatKey?.Value ?? KeyCode.T;
        public static KeyCode OverlayKeyValue => OverlayKey?.Value ?? KeyCode.F8;
        public static int ChatLinesValue => ChatLines?.Value ?? 8;
        public static float ChatFadeValue => ChatFadeSeconds?.Value ?? 12f;
        public static float ToastSecondsValue => ToastSeconds?.Value ?? 4f;
        public static bool InjectValue => InjectMenuButtons?.Value ?? true;
        public static KeyCode PingKeyValue => PingKey?.Value ?? KeyCode.V;
        public static float PingSecondsValue => Mathf.Clamp(PingSeconds?.Value ?? 8f, 1f, 60f);
        public static int PingMaxPerPlayerValue => Mathf.Clamp(PingMaxPerPlayer?.Value ?? 3, 1, 10);
        public static float PingRangeValue => Mathf.Clamp(PingRange?.Value ?? 300f, 10f, 2000f);
        public static float PingVolumeValue => Mathf.Clamp01(PingVolume?.Value ?? 0.3f);
        public static bool DeathToastsValue => DeathToasts?.Value ?? true;
        public static float ScaleValue => Mathf.Clamp(UiScale?.Value ?? 1f, 0.5f, 3f);
    }
}
