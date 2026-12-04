using BepInEx.Configuration;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    /// <summary>
    /// Spectator / killcam keys (config section [Spectator], bindable in the F7 KEY BINDINGS tab). Up to three keys per
    /// action, the defaults are the keys that were hard-coded before 0.3.12: next = left mouse / E / ']', previous = right
    /// mouse / Q / '[', skip the killcam = Space (any next / previous key skips it too). None = unused slot.
    /// Bound on first use (no module needs to call Bind), so the entries exist in the config file once the UI starts.
    /// </summary>
    internal static class SpectateKeys
    {
        public static ConfigEntry<KeyCode>[] Next, Prev;
        public static ConfigEntry<KeyCode> SkipKillcam;

        public static readonly KeyCode[] NextDefaults = { KeyCode.Mouse0, KeyCode.E, KeyCode.RightBracket };
        public static readonly KeyCode[] PrevDefaults = { KeyCode.Mouse1, KeyCode.Q, KeyCode.LeftBracket };
        public const KeyCode SkipDefault = KeyCode.Space;

        private static bool _bound;

        public static void Ensure()
        {
            if (_bound) return;
            var cfg = Plugin.Instance != null ? Plugin.Instance.Config : null;
            if (cfg == null) return;
            _bound = true;
            string[] suffix = { "", "Alt", "Alt2" };
            Next = new ConfigEntry<KeyCode>[3];
            Prev = new ConfigEntry<KeyCode>[3];
            for (int i = 0; i < 3; i++)
            {
                Next[i] = cfg.Bind("Spectator", "NextPlayerKey" + suffix[i], NextDefaults[i],
                    "While spectating: watch the next living teammate (also skips the killcam). None = unused.");
                Prev[i] = cfg.Bind("Spectator", "PreviousPlayerKey" + suffix[i], PrevDefaults[i],
                    "While spectating: watch the previous living teammate (also skips the killcam). None = unused.");
            }
            SkipKillcam = cfg.Bind("Spectator", "SkipKillcamKey", SkipDefault, "Ends the killcam after your death early. None = only the next / previous keys skip it.");
        }

        private static bool Down(KeyCode k) => k != KeyCode.None && UI.KeyBinds.Down(k);

        private static bool AnyDown(ConfigEntry<KeyCode>[] slots, KeyCode[] defaults)
        {
            for (int i = 0; i < defaults.Length; i++)
                if (Down(slots != null && slots[i] != null ? slots[i].Value : defaults[i])) return true;
            return false;
        }

        /// <summary>Keys are ignored while the mod's window, a key capture or the chat input has the keyboard.</summary>
        private static bool Blocked => UI.UiInput.Capturing || UI.KeyBinds.BlocksHotkeys;

        public static bool NextDown() { Ensure(); return Logged("next teammate", !Blocked && AnyDown(Next, NextDefaults)); }
        public static bool PrevDown() { Ensure(); return Logged("previous teammate", !Blocked && AnyDown(Prev, PrevDefaults)); }
        public static bool SkipDown() { Ensure(); return Logged("skip killcam", !Blocked && Down(SkipKillcam != null ? SkipKillcam.Value : SkipDefault)); }

        private static bool Logged(string what, bool down)
        {
            if (down) CtLog.Info("[Keys] spectate key: " + what);
            return down;
        }
    }
}
