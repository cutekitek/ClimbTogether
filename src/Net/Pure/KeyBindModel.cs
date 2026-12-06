using System;
using System.Collections.Generic;

namespace ClimbTogether.Networking
{
    public sealed class KeySlot
    {
        public string Action;
        public int Slot;
        public int Key;

        public KeySlot(string action, int slot, int key) { Action = action; Slot = slot; Key = key; }
        public override string ToString() => Action + "[" + Slot + "]=" + Key;
    }

    public struct KeyConflict
    {
        public KeySlot A, B;
        public override string ToString() => A + " / " + B;
    }

    public enum CaptureOutcome { Assigned, Cancelled, Rejected }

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

        public static CaptureOutcome Capture(int pressed, int cancelKey, ICollection<int> forbidden)
        {
            if (pressed == cancelKey) return CaptureOutcome.Cancelled;
            if (pressed == None || (forbidden != null && forbidden.Contains(pressed))) return CaptureOutcome.Rejected;
            return CaptureOutcome.Assigned;
        }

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
