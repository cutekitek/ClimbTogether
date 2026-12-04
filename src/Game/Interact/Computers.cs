using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;

namespace ClimbTogether.Game.Interact
{
    /// <summary>
    /// Breakroom computers (OS_Computer_Interface) are per player: every peer uses its own copy of the computer
    /// (camera takeover, OS windows, perk page offers / rerolls / picks, injector lever). The clickables that drive a
    /// computer (the button that calls ActivateComputer, the injector lever that calls SetLeverState, anything inside the
    /// computer's hierarchy) are therefore NOT replicated by <see cref="Clickables"/>: replaying a client's press on the
    /// host would pull the host's own player into the host's computer and pull the host's lever.
    /// World effects of computer apps stay replicated separately: App_Unlocker "unlock" events (Devices2), item-printer
    /// prints (Devices2), roach costs (shared pool, Economy). Perk-page flags are kept local by Economy.PerkComputers.
    /// </summary>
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

        /// <summary>True for clickables that only drive the local player's own computer session.</summary>
        public static bool IsLocalOnly(Component c)
        {
            if (c == null) return false;
            int key = c.GetInstanceID();
            if (_localOnly.TryGetValue(key, out bool v)) return v;
            v = c.GetComponentInParent<OS_Computer_Interface>() != null;
            if (!v) v = PrivateChambers.IsEntryControl(c);   // Rho monolith portal: only the presser goes in (PrivateChambers)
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
