using BepInEx.Configuration;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.UI.Voice
{
    public enum VoiceCodecChoice { Auto, Fallback }

    /// <summary>Mixer group voices play through: None (straight to the listener: only the game's master volume applies),
    /// UI (the game's UI sound group), Game (the in-world effects group: faded out at the end of a run, pitch-shifted in
    /// slow motion).</summary>
    public enum VoiceOutputMixer { None, UI, Game }

    /// <summary>Config section "Voice". Host* entries only matter on the host (replicated to everyone).</summary>
    internal static class VoiceConfig
    {
        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<VoiceInputMode> InputMode;
        public static ConfigEntry<KeyCode> PushToTalkKey;
        public static ConfigEntry<float> ThresholdDb;
        public static ConfigEntry<bool> MicMuted;
        public static ConfigEntry<string> MicDevice;
        public static ConfigEntry<float> MicGain;
        public static ConfigEntry<bool> TestLoopback;
        public static ConfigEntry<bool> AutoGain;
        public static ConfigEntry<float> AutoGainTargetDb;
        public static ConfigEntry<float> AutoGainMaxBoostDb;
        public static ConfigEntry<VoiceOutputMixer> OutputMixer;
        public static ConfigEntry<float> PlaybackBoostDb;
        public static ConfigEntry<float> OutputVolume;
        public static ConfigEntry<float> Rolloff;
        public static ConfigEntry<VoiceCodecChoice> Codec;
        public static ConfigEntry<bool> Indicators;
        public static ConfigEntry<string> PlayerSettings;
        public static ConfigEntry<bool> HostEnabled;
        public static ConfigEntry<float> HostRange;

        private static bool _bound;
        private static VoicePlayerPrefs _prefs;

        public static void Bind(ConfigFile cfg)
        {
            if (_bound || cfg == null) return;
            _bound = true;
            Enabled = cfg.Bind("Voice", "Enabled", true, "Proximity voice chat on this machine (hear others and talk). False = never use the microphone and receive no voice.");
            InputMode = cfg.Bind("Voice", "InputMode", VoiceInputMode.VoiceActivity, "VoiceActivity (talk when your level is above ActivationThresholdDb), PushToTalk (hold PushToTalkKey) or Off (listen only, the microphone stays closed).");
            PushToTalkKey = cfg.Bind("Voice", "PushToTalkKey", KeyCode.B, "Push-to-talk key (InputMode = PushToTalk). Default B: unbound in the vanilla controls; V is the ping key, T the chat key.");
            ThresholdDb = cfg.Bind("Voice", "ActivationThresholdDb", -42f, new ConfigDescription("Voice activity threshold in dBFS (lower = more sensitive).", new AcceptableValueRange<float>(-70f, -10f)));
            MicMuted = cfg.Bind("Voice", "MicMuted", false, "Microphone muted (toggle in the pause menu player list). The microphone is closed while muted.");
            MicDevice = cfg.Bind("Voice", "MicrophoneDevice", "", "Input device (Settings > Audio > Input Device). Empty = the system default device. Steam voice always records the system default device, so a specific device here always uses Unity's microphone capture and the built-in ADPCM codec.");
            MicGain = cfg.Bind("Voice", "MicrophoneGain", VoiceMicGain.Default, new ConfigDescription("Microphone volume, applied before the voice activity check and the encoder (Settings > Audio > Mic Volume). 2 = +6 dB (the default); loud peaks are soft-clipped. Steam voice packets can't be re-encoded, so for Steam frames the gain travels in the frame header and every receiver applies it.", new AcceptableValueRange<float>(VoiceMicGain.Min, VoiceMicGain.Max)));
            TestLoopback = cfg.Bind("Voice", "MicTestLoopback", false, "Settings > Audio > Hear Myself: while the audio settings page is open and the microphone is being tested (or is live in a session), play your own voice back as the others hear it (after the activation gate and the codec).");
            AutoGain = cfg.Bind("Voice", "AutoGain", true, "Level every player's voice to a common loudness on your side (receiver automatic gain control, per player): quiet microphones are boosted up to AutoGainMaxBoostDb, loud ones turned down; silence is never boosted; a limiter stops clipping. Your per-player volumes apply on top.");
            AutoGainTargetDb = cfg.Bind("Voice", "AutoGainTargetDb", -16f, new ConfigDescription("Auto gain target loudness in dBFS RMS (higher = louder voices).", new AcceptableValueRange<float>(-30f, -10f)));
            PlaybackBoostDb = cfg.Bind("Voice", "PlaybackBoostDb", VoicePlayback.DefaultBoostDb, new ConfigDescription("Make-up gain on every voice at playback, in dB. The game's own sound is mixed hot (measured: as loud as a 0 dBFS RMS source), so voices get this boost and may go above full scale in the mix (soft-limited at +8 dBFS). Lower it if voices are too loud.", new AcceptableValueRange<float>(0f, VoicePlayback.MaxBoostDb)));
            AutoGainMaxBoostDb = cfg.Bind("Voice", "AutoGainMaxBoostDb", 18f, new ConfigDescription("Most the auto gain may raise a quiet voice, in dB.", new AcceptableValueRange<float>(0f, 30f)));
            OutputMixer = cfg.Bind("Voice", "OutputMixer", VoiceOutputMixer.None, "Mixer group voices play through. None (default): straight to the listener, only the game's master volume applies. UI: the game's UI sound group. Game: the in-world effects group (faded at the end of a run, pitch-shifted in slow motion).");
            OutputVolume = cfg.Bind("Voice", "OutputVolume", 1f, new ConfigDescription("Overall voice volume (on top of the game's master volume and per-player volumes).", new AcceptableValueRange<float>(0f, 2f)));
            Rolloff = cfg.Bind("Voice", "Rolloff", 1.5f, new ConfigDescription("How fast voices fade with distance: gain = (1 - d/range)^Rolloff beyond 2 m (1 = linear).", new AcceptableValueRange<float>(0.5f, 4f)));
            Codec = cfg.Bind("Voice", "Codec", VoiceCodecChoice.Auto, "Auto: Steam voice (Opus) when every player has Steam, else the built-in ADPCM codec. Fallback: always ADPCM.");
            Indicators = cfg.Bind("Voice", "SpeakingIndicators", true, "Show a speaker icon above players who talk, and a microphone icon while you transmit.");
            PlayerSettings = cfg.Bind("Voice", "PlayerSettings", "", "Per-player volume and mute (set from the pause menu player list): key=volume,mute;... Keys are s<SteamID> or n<name>.");
            HostEnabled = cfg.Bind("Voice", "HostEnabled", true, "Host only: proximity voice chat for the session (also the lobby toggle). Off = nobody captures or sends.");
            HostRange = cfg.Bind("Voice", "HostRange", VoiceSessionSettings.DefaultRange, new ConfigDescription("Host only: hearing range in metres.", new AcceptableValueRange<float>(VoiceSessionSettings.MinRange, VoiceSessionSettings.MaxRange)));
        }

        public static bool EnabledValue => Enabled?.Value ?? true;
        public static VoiceInputMode ModeValue => InputMode?.Value ?? VoiceInputMode.VoiceActivity;
        public static KeyCode PttKeyValue => PushToTalkKey?.Value ?? KeyCode.B;
        public static float ThresholdValue => Mathf.Clamp(ThresholdDb?.Value ?? -42f, -70f, -10f);
        public static bool MicMutedValue => MicMuted?.Value ?? false;
        public static float MicGainValue => VoiceMicGain.Clamp(MicGain?.Value ?? VoiceMicGain.Default);
        public static string MicDeviceValue => MicDevice?.Value ?? "";
        public static bool TestLoopbackValue => TestLoopback?.Value ?? false;
        public static bool AutoGainValue => AutoGain?.Value ?? true;
        public static float AutoGainTargetValue => Mathf.Clamp(AutoGainTargetDb?.Value ?? -16f, -30f, -10f);
        public static float PlaybackBoostValue => Mathf.Clamp(PlaybackBoostDb?.Value ?? VoicePlayback.DefaultBoostDb, 0f, VoicePlayback.MaxBoostDb);
        public static float AutoGainMaxBoostValue => Mathf.Clamp(AutoGainMaxBoostDb?.Value ?? 18f, 0f, 30f);
        public static VoiceOutputMixer OutputMixerValue => OutputMixer?.Value ?? VoiceOutputMixer.None;
        public static float OutputVolumeValue => Mathf.Clamp(OutputVolume?.Value ?? 1f, 0f, 2f);
        public static float RolloffValue => Mathf.Clamp(Rolloff?.Value ?? 1.5f, 0.5f, 4f);
        public static bool IndicatorsValue => Indicators?.Value ?? true;
        public static bool HostEnabledValue => HostEnabled?.Value ?? true;
        public static float HostRangeValue => VoiceSessionSettings.ClampRange(HostRange?.Value ?? VoiceSessionSettings.DefaultRange);

        public static VoicePlayerPrefs Prefs
        {
            get
            {
                if (_prefs == null) _prefs = VoicePlayerPrefs.Parse(PlayerSettings?.Value ?? "");
                return _prefs;
            }
        }

        public static void ReloadPrefs() => _prefs = null;

        public static void SavePrefs()
        {
            if (PlayerSettings == null || _prefs == null) return;
            string s = _prefs.Serialize();
            if (s != PlayerSettings.Value) PlayerSettings.Value = s;
        }
    }
}
