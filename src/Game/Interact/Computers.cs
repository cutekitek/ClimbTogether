using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;

namespace ClimbTogether.Game.Interact
{
    public static class Computers
    {
        private static readonly Dictionary<int, bool> _localOnly = new Dictionary<int, bool>();
        public static int LocalPresses;

        public static void Reset() => _localOnly.Clear();

        public static void OnLevelIndexed(ushort level, Transform root)
        {
            if (root == null) return;
            foreach (var pc in root.GetComponentsInChildren<OS_Computer_Interface>(true))
                if (pc != null && pc.lever != null) _localOnly[pc.lever.GetInstanceID()] = true;
        }

        public static bool IsLocalOnly(Component c)
        {
            if (c == null) return false;
            int key = c.GetInstanceID();
            if (_localOnly.TryGetValue(key, out bool v)) return v;
            v = c.GetComponentInParent<OS_Computer_Interface>() != null;
            if (!v) v = PrivateChambers.IsEntryControl(c);
            if (!v && c is CL_Button b)
            {
                v = TargetsComputer(b.activeEvent);
                if (!v && b is CL_ToggleButton t) v = TargetsComputer(t.onEvent) || TargetsComputer(t.offEvent);
            }
            _localOnly[key] = v;
            return v;
        }

        private static bool TargetsComputer(UnityEventBase ev)
        {
            if (ev == null) return false;
            int n = ev.GetPersistentEventCount();
            for (int i = 0; i < n; i++)
            {
                var t = ev.GetPersistentTarget(i);
                if (t is OS_Computer_Interface || t is OS_Manager) return true;
            }
            return false;
        }

        public static string Describe() => $"computers localOnlyPresses={LocalPresses} known={_localOnly.Count}";
    }
}
