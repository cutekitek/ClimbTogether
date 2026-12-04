using System;
using System.Collections.Generic;

namespace ClimbTogether.Networking
{
    /// <summary>One key slot of a bindable action. <see cref="Key"/> is a UnityEngine.KeyCode value (0 = None: unbound).</summary>
    public sealed class KeySlot
    {
        public string Action;
        public int Slot;
        public int Key;

        public KeySlot(string action, int slot, int key) { Action = action; Slot = slot; Key = key; }
        public override string ToString() => Action + "[" + Slot + "]=" + Key;
    }

    /// <summary>Two slots of different actions bound to the same key.</summary>
    public struct KeyConflict
    {
        public KeySlot A, B;
        public override string ToString() => A + " / " + B;
    }

    /// <summary>What a key press does while a slot waits for a new key.</summary>
    public enum CaptureOutcome { Assigned, Cancelled, Rejected }

    /// <summary>
    /// Rules of the key binding tab (Unity-free, unit-tested; the UI side is UI/KeyBinds.cs):
    /// <list type="bullet">
    /// <item>Conflicts: two slots of different actions with the same key, unless the pair may share it
    /// (<c>mayShare</c>: e.g. "skip the killcam" and "spectate next" never act at the same time). Unbound slots never
    /// conflict. They are warnings: the bind is kept, both actions fire.</item>
    /// <item>Assign: a key already bound in another slot of the SAME action is cleared there (no duplicate slots).</item>
    /// <item>Capture: the cancel key (Escape) cancels; a key in the action's forbidden set is rejected (the slot keeps its
    /// key); anything else is assigned.</item>
    /// </list>
    /// </summary>
    public static class KeyBindModel
    {
        public const int None = 0;

        public static List<KeyConflict> Conflicts(IList<KeySlot> slots, Func<string, string, bool> mayShare = null)
        {
            var result = new List<KeyConflict>();
            if (slots == null) return result;
            for (int i = 0; i < slots.Count; i++)
            {
                var a = slots[i];
                if (a == null || a.Key == None) continue;
                for (int j = i + 1; j < slots.Count; j++)
                {
                    var b = slots[j];
                    if (b == null || b.Key != a.Key || b.Action == a.Action) continue;
                    if (mayShare != null && (mayShare(a.Action, b.Action) || mayShare(b.Action, a.Action))) continue;
                    result.Add(new KeyConflict { A = a, B = b });
                }
            }
            return result;
        }

        /// <summary>Actions (other than <paramref name="action"/>) that already use <paramref name="key"/> and may not share it.</summary>
        public static List<string> ConflictingActions(IList<KeySlot> slots, string action, int key, Func<string, string, bool> mayShare = null)
        {
            var result = new List<string>();
            if (slots == null || key == None) return result;
            foreach (var s in slots)
            {
                if (s == null || s.Key != key || s.Action == action || result.Contains(s.Action)) continue;
                if (mayShare != null && (mayShare(action, s.Action) || mayShare(s.Action, action))) continue;
                result.Add(s.Action);
            }
            return result;
        }

        /// <summary>
        /// Binds <paramref name="key"/> to slot <paramref name="slot"/> of <paramref name="action"/>. Returns every slot that
        /// changed (the target first, then same-action slots that held the key and were cleared). Nothing changes when the
        /// slot already has the key.
        /// </summary>
        public static List<KeySlot> Assign(IList<KeySlot> slots, string action, int slot, int key)
        {
            var changed = new List<KeySlot>();
            if (slots == null) return changed;
            KeySlot target = null;
            foreach (var s in slots) if (s != null && s.Action == action && s.Slot == slot) { target = s; break; }
            if (target == null || target.Key == key) return changed;
            target.Key = key;
            changed.Add(target);
            if (key == None) return changed;
            foreach (var s in slots)
                if (s != null && s != target && s.Action == action && s.Key == key) { s.Key = None; changed.Add(s); }
            return changed;
        }

        /// <summary>Decides a key press during capture.</summary>
        public static CaptureOutcome Capture(int pressed, int cancelKey, ICollection<int> forbidden)
        {
            if (pressed == cancelKey) return CaptureOutcome.Cancelled;
            if (pressed == None || (forbidden != null && forbidden.Contains(pressed))) return CaptureOutcome.Rejected;
            return CaptureOutcome.Assigned;
        }

        /// <summary>True when every slot holds its default (defaults[i] for slot i, missing = None).</summary>
        public static bool IsDefault(IList<int> keys, IList<int> defaults)
        {
            int n = Math.Max(keys?.Count ?? 0, defaults?.Count ?? 0);
            for (int i = 0; i < n; i++)
            {
                int k = keys != null && i < keys.Count ? keys[i] : None;
                int d = defaults != null && i < defaults.Count ? defaults[i] : None;
                if (k != d) return false;
            }
            return true;
        }
    }
}
