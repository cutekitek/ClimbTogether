using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;

namespace ClimbTogether.Game.World
{
    internal static class FlagSync
    {
        internal const int MaxName = 128, MaxData = 2048;
        private static readonly List<FlagSetMsg> _buffer = new List<FlagSetMsg>();
        private static readonly Dictionary<UT_FlagToggle, bool> _toggles = new Dictionary<UT_FlagToggle, bool>();
        public static int Applied, Requested, Broadcast;

        internal static void Init()
        {
            Net.On<FlagSetMsg>(OnFlagSet);
            Net.On<FlagRequestMsg>(OnFlagRequest);
            JoinSync.Register("flags", 10, WriteSnapshot, ReadSnapshot);
        }

        internal static void ResetClient() { _buffer.Clear(); _toggles.Clear(); }

        internal static void ToggleEnabled(UT_FlagToggle t)
        {
            if (Net.IsClient && t != null) _toggles[t] = t.gameObject.activeSelf;
        }

        private static void RefreshToggles()
        {
            if (_toggles.Count == 0) return;
            foreach (var t in new List<UT_FlagToggle>(_toggles.Keys))
            {
                if (t == null) { _toggles.Remove(t); continue; }
                bool want = CL_GameManager.HasActiveFlag(t.flag, t.useUnlockAll) != t.hideIfTrue;
                if (want == _toggles[t]) continue;
                _toggles[t] = want;
                t.gameObject.SetActive(want);
            }
        }

        internal static bool IsLocalOnly(string name) => Economy.SharedPerkEffects.IsPersonalFlag(name) || Interact.RecoveryLocker.IsPoolFlag(name) || Interact.EquipmentLockers.IsLockerFlag(name);

        internal static bool IsUnlockFlag(string name) => name != null && name.StartsWith("unlock_", StringComparison.Ordinal);

        private static bool Valid(string name, string data) => !string.IsNullOrEmpty(name) && name.Length <= MaxName && (data == null || data.Length <= MaxData);


        internal static bool Fits(string name, string data)
        {
            if (Valid(name, data)) return true;
            CtLog.Warn($"[World] flag '{name}' is too long to share ({data?.Length ?? 0} chars): kept local");
            return false;
        }

        internal static void HostBroadcast(string name, bool state, string data, bool presession)
        {
            if (!Fits(name, data)) return;
            Broadcast++;
            Net.Send(new FlagSetMsg { Name = name, State = state, Data = data ?? "", Presession = presession }, Target.Others);
        }

        private static void OnFlagRequest(FlagRequestMsg m, MessageContext ctx)
        {
            if (!Net.IsHost || !Valid(m.Name, m.Data) || CL_GameManager.gMan == null || IsUnlockFlag(m.Name) || IsLocalOnly(m.Name)) return;
            Requested++;
            using (Net.Suppress()) CL_GameManager.SetGameFlag(m.Name, m.State, m.Data ?? "", save: false, presession: m.Presession);
            HostBroadcast(m.Name, m.State, m.Data, m.Presession);
        }


        private static void OnFlagSet(FlagSetMsg m, MessageContext ctx)
        {
            if (!Net.IsClient || !ctx.FromHost || !Valid(m.Name, m.Data)) return;
            if (CL_GameManager.gMan == null || !RunLifecycle.ClientStarted)
            {
                _buffer.RemoveAll(b => b.Name == m.Name);
                _buffer.Add(m);
                return;
            }
            Apply(m.Name, m.State, m.Data, m.Presession);
            RefreshToggles();
        }

        private static void Apply(string name, bool state, string data, bool presession)
        {
            Applied++;
            using (Net.Suppress()) CL_GameManager.SetGameFlag(name, state, data ?? "", save: false, presession: presession);
        }

        internal static void ClientAfterStart()
        {
            var gm = CL_GameManager.gMan;
            if (gm == null) return;
            try
            {
                var saved = StatManager.saveData?.flags;
                if (saved != null && saved.Count > 0 && gm.sessionFlags != null)
                {
                    var names = new HashSet<string>();
                    foreach (var f in saved) if (f != null && f.name != null) names.Add(f.name);
                    int removed = gm.sessionFlags.RemoveAll(f => f != null && names.Contains(f.name));
                    WorldAccess.RebuildSessionFlagDictionary(gm);
                    CtLog.Debug($"[World] removed {removed} profile flags from the client session");
                }
            }
            catch (Exception e) { CtLog.Error("[World] client flag reset", e); }
            foreach (var m in _buffer) Apply(m.Name, m.State, m.Data, m.Presession);
            _buffer.Clear();
            RefreshToggles();
        }


        private static void WriteSnapshot(BitWriter w)
        {
            var flags = CL_GameManager.gMan?.sessionFlags;
            int n = flags == null ? 0 : Math.Min(flags.Count, 4096);
            var valid = new List<CL_GameManager.SessionFlag>(n);
            for (int i = 0; i < n; i++)
                if (flags[i] != null && Valid(flags[i].name, flags[i].data) && !IsLocalOnly(flags[i].name)) valid.Add(flags[i]);
            w.WriteVarUInt((uint)valid.Count);
            foreach (var f in valid) { w.WriteString(f.name, MaxName); w.WriteBool(f.state); w.WriteString(f.data ?? "", MaxData); }
        }

        private static void ReadSnapshot(BitReader r)
        {
            uint n = r.ReadVarUInt();
            if (n > 4096) { r.MarkOverflow(); return; }
            for (uint i = 0; i < n && !r.Overflow; i++)
            {
                var m = new FlagSetMsg { Name = r.ReadString(MaxName), State = r.ReadBool(), Data = r.ReadString(MaxData) };
                if (!Valid(m.Name, m.Data)) continue;
                if (CL_GameManager.gMan == null || !RunLifecycle.ClientStarted) { _buffer.RemoveAll(b => b.Name == m.Name); _buffer.Add(m); }
                else Apply(m.Name, m.State, m.Data, false);
            }
            if (CL_GameManager.gMan != null && RunLifecycle.ClientStarted) RefreshToggles();
        }
    }

    [CriticalPatch]
    [HarmonyPatch(typeof(CL_GameManager), nameof(CL_GameManager.SetGameFlag))]
    internal static class Patch_CL_GameManager_SetGameFlag
    {
        private static bool Prefix(string name, bool state, string data, ref bool save, bool presession, ref CL_GameManager.SessionFlag __result, out bool __state)
        {
            __state = save && state && !presession;
            if (!Net.Active || CL_GameManager.gMan == null) return true;
            if (Net.Suppressed) { save = false; return true; }
            if (Net.IsClient)
            {
                if (Interact.EquipmentLockers.IsLockerFlag(name)) return true;
                save = false;
                if (FlagSync.IsUnlockFlag(name) && RunLifecycle.ClientFollowing) { HostProgression.UnlockFlagsKept++; __result = CL_GameManager.GetGameFlag(name); return false; }
                if (FlagSync.IsLocalOnly(name)) return true;
                if (!string.IsNullOrEmpty(name) && FlagSync.Fits(name, data))
                    Net.Send(new FlagRequestMsg { Name = name, State = state, Data = data ?? "", Presession = presession }, Target.Host);
            }
            return true;
        }

        private static void Postfix(string name, bool state, string data, bool presession, bool __state)
        {
            if (__state && Net.Active && !Net.Suppressed) SharedUnlocks.FlagSaved(name, data);
            if (Net.IsHost && !Net.Suppressed && !string.IsNullOrEmpty(name) && !FlagSync.IsLocalOnly(name)) FlagSync.HostBroadcast(name, state, data, presession);
        }
    }

    [CriticalPatch]
    [HarmonyPatch(typeof(CL_GameManager), "SetupFlags")]
    internal static class Patch_CL_GameManager_SetupFlags
    {
        private static bool Prefix() => !Net.IsClient;
    }

    [HarmonyPatch(typeof(UT_FlagToggle), "OnEnable")]
    internal static class Patch_UT_FlagToggle_OnEnable
    {
        private static void Postfix(UT_FlagToggle __instance) => FlagSync.ToggleEnabled(__instance);
    }

    [HarmonyPatch(typeof(CL_GameManager), nameof(CL_GameManager.HasActiveFlag))]
    internal static class Patch_CL_GameManager_HasActiveFlag
    {
        private static bool Prefix(string name, ref bool __result)
        {
            if (!Net.IsClient || !RunLifecycle.ClientFollowing || string.IsNullOrEmpty(name)) return true;
            var gm = CL_GameManager.gMan;
            var dict = gm != null && WorldAccess.GM_sessionFlagDict != null ? WorldAccess.GM_sessionFlagDict(gm) : null;
            if (dict == null) return true;
            __result = dict.TryGetValue(name, out var f) && f != null && f.state;
            return false;
        }
    }
}
