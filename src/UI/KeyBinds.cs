using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using ClimbTogether.Game.Players;
using ClimbTogether.Networking;
using ClimbTogether.UI.Voice;
using UnityEngine;

namespace ClimbTogether.UI
{
    /// <summary>One bindable action of the mod: 1..3 key slots, each a <c>ConfigEntry&lt;KeyCode&gt;</c>.</summary>
    internal sealed class KeyAction
    {
        public string Id, Label, Help, Group;
        public Func<ConfigEntry<KeyCode>>[] Entries;
        public KeyCode[] Defaults;
        public bool CanUnbind = true;
        /// <summary>Only read while the game ignores its own input (spectating): the game's bindings are not a conflict.</summary>
        public bool IgnoresGameBinds;
        /// <summary>Keys this action refuses (e.g. left mouse for the menu key: every click in the window would close it).</summary>
        public HashSet<int> Forbidden = new HashSet<int>();
        public string ForbiddenWhy;

        public int SlotCount => Defaults.Length;

        public KeyCode Get(int slot)
        {
            var e = Entries[slot]?.Invoke();
            return e != null ? e.Value : Defaults[slot];
        }
    }

    /// <summary>
    /// Every key the mod reads, its bindings and the key capture of the KEY BINDINGS tab (<see cref="KeyBindsTab"/>; rules
    /// in <see cref="KeyBindModel"/>). All of the mod's hotkeys are read through <see cref="Down"/> / <see cref="Held"/>:
    /// they are quiet while a slot waits for a key (and the frame after, so the captured key does not also fire its
    /// action), and the dev action <c>presskey</c> can simulate a press (quiet test instances have no keyboard).
    /// Changes go straight into the BepInEx config entries (saved at once, read every frame, so they apply immediately).
    /// </summary>
    internal static class KeyBinds
    {
        private static List<KeyAction> _actions;
        private static KeyCode[] _pollKeys;

        public static KeyAction CaptureAction { get; private set; }
        public static int CaptureSlot { get; private set; } = -1;
        private static int _blockUntilFrame = -1;
        private static float _captureStarted;
        public static string LastMessage = "";
        public static float LastMessageTime;

        /// <summary>A slot waits for a key.</summary>
        public static bool Capturing => CaptureAction != null;

        /// <summary>Hotkeys are off: capturing, or the frame right after a capture ended.</summary>
        public static bool BlocksHotkeys => Capturing || Time.frameCount <= _blockUntilFrame;

        // ------------------------------------------------------------------ registry

        public static IReadOnlyList<KeyAction> Actions
        {
            get
            {
                if (_actions == null) Build();
                return _actions;
            }
        }

        private static KeyAction Single(string id, string group, string label, string help, Func<ConfigEntry<KeyCode>> e, KeyCode def) =>
            new KeyAction { Id = id, Group = group, Label = label, Help = help, Entries = new[] { e }, Defaults = new[] { def } };

        private static void Build()
        {
            SpectateKeys.Ensure();
            _actions = new List<KeyAction>
            {
                Single("menu", "GENERAL", "Multiplayer menu", "Opens / closes this window (General.MenuKey).", () => CtConfig.MenuKey, KeyCode.F7),
                Single("chat", "GENERAL", "Chat", "Opens the chat line in a session (UI.ChatKey).", () => UiConfig.ChatKey, KeyCode.T),
                Single("ping", "GENERAL", "Ping", "Marks the spot you look at for every player (UI.PingKey).", () => UiConfig.PingKey, KeyCode.V),
                Single("overlay", "GENERAL", "Network stats overlay", "Shows / hides the network overlay (UI.OverlayKey).", () => UiConfig.OverlayKey, KeyCode.F8),
                Single("ptt", "VOICE", "Push-to-talk", "Hold to talk when the voice input mode is PushToTalk (Voice.PushToTalkKey).", () => VoiceConfig.PushToTalkKey, KeyCode.B),
                new KeyAction
                {
                    Id = "next", Group = "SPECTATING", Label = "Next teammate", Help = "While dead: watch the next living teammate; also skips the killcam ([Spectator] NextPlayerKey*).",
                    Entries = new Func<ConfigEntry<KeyCode>>[] { () => Slot(SpectateKeys.Next, 0), () => Slot(SpectateKeys.Next, 1), () => Slot(SpectateKeys.Next, 2) },
                    Defaults = (KeyCode[])SpectateKeys.NextDefaults.Clone(),
                },
                new KeyAction
                {
                    Id = "prev", Group = "SPECTATING", Label = "Previous teammate", Help = "While dead: watch the previous living teammate; also skips the killcam ([Spectator] PreviousPlayerKey*).",
                    Entries = new Func<ConfigEntry<KeyCode>>[] { () => Slot(SpectateKeys.Prev, 0), () => Slot(SpectateKeys.Prev, 1), () => Slot(SpectateKeys.Prev, 2) },
                    Defaults = (KeyCode[])SpectateKeys.PrevDefaults.Clone(),
                },
                Single("skip", "SPECTATING", "Skip killcam", "Ends the killcam after your death early ([Spectator] SkipKillcamKey).", () => SpectateKeys.SkipKillcam, SpectateKeys.SkipDefault),
            };
            var menu = _actions[0];
            menu.CanUnbind = false;
            menu.Forbidden.Add((int)KeyCode.Mouse0);
            menu.Forbidden.Add((int)KeyCode.Mouse1);
            menu.ForbiddenWhy = "the left / right mouse button can't open the menu (every click in it would close it)";
            foreach (var a in _actions) if (a.Group == "SPECTATING") a.IgnoresGameBinds = true;   // the dead player's input is locked
        }

        /// <summary>The game's own actions on this key ("" = none, or the action is only read while the game ignores input).</summary>
        public static string GameConflict(KeyAction a, KeyCode key) => a == null || a.IgnoresGameBinds ? "" : GameBindings.Describe(key);

        private static ConfigEntry<KeyCode> Slot(ConfigEntry<KeyCode>[] a, int i) => a != null && i < a.Length ? a[i] : null;

        public static KeyAction Find(string id) => Actions.FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase));

        /// <summary>The "skip the killcam" key may be the same as a spectate key: during the killcam those only skip it.</summary>
        internal static bool MayShare(string a, string b) => a == "skip" && (b == "next" || b == "prev");

        public static List<KeySlot> Snapshot()
        {
            var l = new List<KeySlot>();
            foreach (var a in Actions)
                for (int i = 0; i < a.SlotCount; i++) l.Add(new KeySlot(a.Id, i, (int)a.Get(i)));
            return l;
        }

        /// <summary>Labels of other mod actions using this key.</summary>
        public static List<string> ModConflicts(KeyAction a, KeyCode key) =>
            KeyBindModel.ConflictingActions(Snapshot(), a.Id, (int)key, MayShare).Select(id => Find(id)?.Label ?? id).ToList();

        // ------------------------------------------------------------------ changes

        private static void Say(string s)
        {
            LastMessage = s; LastMessageTime = Time.unscaledTime;
            CtLog.Info("[Keys] " + s);
        }

        /// <summary>Binds a key (None = unbind). Same-action duplicates are cleared; conflicts with other actions are warned.</summary>
        public static string Set(KeyAction a, int slot, KeyCode key)
        {
            if (a == null || slot < 0 || slot >= a.SlotCount) return "no such slot";
            if (key == KeyCode.None && !a.CanUnbind && a.SlotCount == 1) return Note($"{a.Label} can't be unbound");
            if (a.Forbidden.Contains((int)key)) return Note($"{a.Label}: {Name(key)} refused: {a.ForbiddenWhy}");
            var snap = Snapshot();
            KeyCode old = a.Get(slot);
            var changed = KeyBindModel.Assign(snap, a.Id, slot, (int)key);
            if (changed.Count == 0) return Note($"{a.Label} is already {Name(key)}");
            foreach (var c in changed)
            {
                var e = Find(c.Action)?.Entries[c.Slot]?.Invoke();
                if (e != null) e.Value = (KeyCode)c.Key;   // BepInEx saves the config file on set
            }
            string msg = $"{a.Label}{SlotName(a, slot)} = {Name(key)} (was {Name(old)})";
            if (changed.Count > 1) msg += "; removed from its other slot";
            var conflicts = ModConflicts(a, key);
            if (conflicts.Count > 0) msg += "; also used by " + string.Join(", ", conflicts);
            string game = GameConflict(a, key);
            if (game.Length > 0) msg += "; game binding: " + game;
            Say(msg);
            return msg;
        }

        private static string Note(string s) { Say(s); return s; }

        public static string ResetAction(KeyAction a)
        {
            if (a == null) return "no such action";
            for (int i = 0; i < a.SlotCount; i++)
            {
                var e = a.Entries[i]?.Invoke();
                if (e != null) e.Value = a.Defaults[i];
            }
            return Note($"{a.Label} reset to {Keys(a)}");
        }

        public static string ResetAll()
        {
            foreach (var a in Actions)
                for (int i = 0; i < a.SlotCount; i++)
                {
                    var e = a.Entries[i]?.Invoke();
                    if (e != null) e.Value = a.Defaults[i];
                }
            return Note("all keys reset to their defaults");
        }

        public static bool IsDefault(KeyAction a)
        {
            var keys = new List<int>(); var defs = new List<int>();
            for (int i = 0; i < a.SlotCount; i++) { keys.Add((int)a.Get(i)); defs.Add((int)a.Defaults[i]); }
            return KeyBindModel.IsDefault(keys, defs);
        }

        public static string Keys(KeyAction a)
        {
            var l = new List<string>();
            for (int i = 0; i < a.SlotCount; i++) if (a.Get(i) != KeyCode.None) l.Add(Name(a.Get(i)));
            return l.Count == 0 ? "unbound" : string.Join(" / ", l);
        }

        private static string SlotName(KeyAction a, int slot) => a.SlotCount > 1 ? $" (key {slot + 1})" : "";

        // ------------------------------------------------------------------ capture

        public static void StartCapture(KeyAction a, int slot)
        {
            if (a == null || slot < 0 || slot >= a.SlotCount) return;
            CaptureAction = a; CaptureSlot = slot; _captureStarted = Time.unscaledTime;
            Say($"waiting for a key for {a.Label}{SlotName(a, slot)} (Esc cancels)");
        }

        public static void CancelCapture(string why)
        {
            if (!Capturing) return;
            var a = CaptureAction;
            EndCapture();
            Say($"{a.Label}: no change ({why})");
        }

        private static void EndCapture()
        {
            CaptureAction = null; CaptureSlot = -1;
            _blockUntilFrame = Time.frameCount + 1;   // the captured key is still "down" this frame
        }

        /// <summary>Per frame (UiModule.Update, before the hotkeys): the capture takes the first key / mouse button pressed.</summary>
        public static void Update()
        {
            if (!Capturing) return;
            if (!MultiplayerMenu.IsOpen) { CancelCapture("the menu closed"); return; }
            if (Time.unscaledTime - _captureStarted > 15f) { CancelCapture("timed out"); return; }
            if (_pollKeys == null) _pollKeys = PollKeys();
            foreach (var k in _pollKeys)
            {
                if (!RawDown(k)) continue;
                var a = CaptureAction; int slot = CaptureSlot;
                var outcome = KeyBindModel.Capture((int)k, (int)KeyCode.Escape, a.Forbidden);
                if (outcome == CaptureOutcome.Cancelled) { CancelCapture("Esc"); return; }
                if (outcome == CaptureOutcome.Rejected) { Say($"{a.Label}: {Name(k)} refused: {a.ForbiddenWhy}; press another key (Esc cancels)"); return; }
                EndCapture();
                Set(a, slot, k);
                return;
            }
        }

        /// <summary>Keyboard keys and mouse buttons 0..6 (no joystick buttons: the config is per KeyCode, and pads use Rewired).</summary>
        private static KeyCode[] PollKeys()
        {
            var l = new List<KeyCode>();
            foreach (KeyCode k in Enum.GetValues(typeof(KeyCode)))
            {
                if (k == KeyCode.None || k >= KeyCode.JoystickButton0) continue;
                if (!l.Contains(k)) l.Add(k);
            }
            return l.ToArray();
        }

        // ------------------------------------------------------------------ reading keys

        private static readonly Dictionary<KeyCode, int> _simDown = new Dictionary<KeyCode, int>();
        private static readonly Dictionary<KeyCode, float> _simHeld = new Dictionary<KeyCode, float>();

        /// <summary>Dev: the key counts as pressed in the next frame (and held for <paramref name="hold"/> s).</summary>
        public static void Simulate(KeyCode k, float hold)
        {
            _simDown[k] = Time.frameCount + 1;
            _simHeld[k] = Time.unscaledTime + Mathf.Max(0.05f, hold);
        }

        private static bool RawDown(KeyCode k)
        {
            if (k == KeyCode.None) return false;
            if (_simDown.TryGetValue(k, out int f) && f == Time.frameCount) return true;
            try { return Input.GetKeyDown(k); } catch { return false; }
        }

        private static bool RawHeld(KeyCode k)
        {
            if (k == KeyCode.None) return false;
            if (_simHeld.TryGetValue(k, out float until) && Time.unscaledTime < until) return true;
            try { return Input.GetKey(k); } catch { return false; }
        }

        /// <summary>A mod hotkey went down this frame (false while a key is being captured).</summary>
        public static bool Down(KeyCode k) => !BlocksHotkeys && RawDown(k);

        /// <summary>A mod hotkey is held (false while a key is being captured).</summary>
        public static bool Held(KeyCode k) => !BlocksHotkeys && RawHeld(k);

        // ------------------------------------------------------------------ names

        public static string Name(KeyCode k)
        {
            switch (k)
            {
                case KeyCode.None: return "-";
                case KeyCode.Mouse0: return "Left Mouse";
                case KeyCode.Mouse1: return "Right Mouse";
                case KeyCode.Mouse2: return "Middle Mouse";
                case KeyCode.Mouse3: return "Mouse 4";
                case KeyCode.Mouse4: return "Mouse 5";
                case KeyCode.Mouse5: return "Mouse 6";
                case KeyCode.Mouse6: return "Mouse 7";
                case KeyCode.LeftBracket: return "[";
                case KeyCode.RightBracket: return "]";
                case KeyCode.Return: return "Enter";
                default:
                    string s = k.ToString();
                    if (s.StartsWith("Alpha") && s.Length == 6) return s.Substring(5);
                    return s;
            }
        }

        /// <summary>Parses a KeyCode name (case-insensitive), "none" or a number.</summary>
        public static bool TryParse(string s, out KeyCode k)
        {
            k = KeyCode.None;
            if (string.IsNullOrEmpty(s)) return false;
            if (string.Equals(s, "none", StringComparison.OrdinalIgnoreCase)) return true;
            if (int.TryParse(s, out int n)) { k = (KeyCode)n; return Enum.IsDefined(typeof(KeyCode), k); }
            return Enum.TryParse(s, true, out k) && Enum.IsDefined(typeof(KeyCode), k);
        }
    }

    /// <summary>The game's own bindings (Rewired, player 0) of a key, for the conflict warning. Cached for 2 s.</summary>
    internal static class GameBindings
    {
        private static Dictionary<KeyCode, List<string>> _map;
        private static float _until;

        public static string Describe(KeyCode k)
        {
            if (k == KeyCode.None) return "";
            try
            {
                if (_map == null || Time.unscaledTime > _until) { _map = Build(); _until = Time.unscaledTime + 2f; }
                return _map.TryGetValue(k, out var l) ? string.Join(", ", l) : "";
            }
            catch { return ""; }
        }

        private static Dictionary<KeyCode, List<string>> Build()
        {
            var map = new Dictionary<KeyCode, List<string>>();
            if (!Rewired.ReInput.isReady) return map;
            var rp = Rewired.ReInput.players.GetPlayer(0);
            if (rp == null) return map;
            void Add(KeyCode k, string action)
            {
                if (k == KeyCode.None || string.IsNullOrEmpty(action)) return;
                if (!map.TryGetValue(k, out var l)) map[k] = l = new List<string>();
                if (!l.Contains(action)) l.Add(action);
            }
            foreach (var map0 in rp.controllers.maps.GetAllMaps(Rewired.ControllerType.Keyboard))
            {
                if (map0 == null || !map0.enabled) continue;
                foreach (var aem in map0.AllMaps)
                    Add((KeyCode)(int)aem.keyboardKeyCode, Rewired.ReInput.mapping.GetAction(aem.actionId)?.name);   // Rewired KeyboardKeyCode = UnityEngine.KeyCode values
            }
            foreach (var map0 in rp.controllers.maps.GetAllMaps(Rewired.ControllerType.Mouse))
            {
                if (map0 == null || !map0.enabled) continue;
                foreach (var aem in map0.AllMaps)
                    Add(MouseKey(aem.elementIdentifierName), Rewired.ReInput.mapping.GetAction(aem.actionId)?.name);
            }
            return map;
        }

        private static KeyCode MouseKey(string element)
        {
            if (string.IsNullOrEmpty(element)) return KeyCode.None;
            string e = element.ToLowerInvariant();
            if (e.Contains("left")) return KeyCode.Mouse0;
            if (e.Contains("right")) return KeyCode.Mouse1;
            if (e.Contains("middle") || e.EndsWith("button 3")) return KeyCode.Mouse2;
            if (e.EndsWith("button 4")) return KeyCode.Mouse3;
            if (e.EndsWith("button 5")) return KeyCode.Mouse4;
            if (e.EndsWith("button 6")) return KeyCode.Mouse5;
            if (e.EndsWith("button 7")) return KeyCode.Mouse6;
            return KeyCode.None;
        }
    }
}
