using System;
using System.Collections.Generic;
using ClimbTogether.Networking;
using HarmonyLib;

namespace ClimbTogether.Game.World
{
    /// <summary>
    /// Game flags (CL_GameManager.SetGameFlag) are host-authoritative.
    /// <list type="bullet">
    /// <item>Host: every local SetGameFlag is broadcast (FlagSet). This includes the random puzzle flags created by
    /// SetupFlags (sinkcode, chutecode, diverfrequency, diveramplitude), which only the host rolls, and saved flags
    /// such as <c>jackkill</c>.</item>
    /// <item>Client: a local SetGameFlag is applied optimistically (never saved) and sent to the host as a request;
    /// the host applies it and rebroadcasts. Remote flags are applied under Net.Suppress with save:false.</item>
    /// <item>Clients do not read their own profile flags during a host run: HasActiveFlag only consults the session
    /// dictionary (which the host fills through FlagSet and the "flags" JoinSync provider).</item>
    /// </list>
    /// </summary>
    internal static class FlagSync
    {
        private const int MaxName = 128, MaxData = 512;
        // Client: flags received before CL_GameManager.Start ran (keyed by name, last write wins, order kept).
        private static readonly List<FlagSetMsg> _buffer = new List<FlagSetMsg>();
        public static int Applied, Requested, Broadcast;

        internal static void Init()
        {
            Net.On<FlagSetMsg>(OnFlagSet);
            Net.On<FlagRequestMsg>(OnFlagRequest);
            JoinSync.Register("flags", 10, WriteSnapshot, ReadSnapshot);
        }

        internal static void ResetClient() => _buffer.Clear();

        private static bool Valid(string name, string data) => !string.IsNullOrEmpty(name) && name.Length <= MaxName && (data == null || data.Length <= MaxData);

        // ---------------------------------------------------------------- host

        internal static void HostBroadcast(string name, bool state, string data, bool presession)
        {
            Broadcast++;
            Net.Send(new FlagSetMsg { Name = name, State = state, Data = data ?? "", Presession = presession }, Target.Others);
        }

        private static void OnFlagRequest(FlagRequestMsg m, MessageContext ctx)
        {
            if (!Net.IsHost || !Valid(m.Name, m.Data) || CL_GameManager.gMan == null) return;
            Requested++;
            using (Net.Suppress()) CL_GameManager.SetGameFlag(m.Name, m.State, m.Data ?? "", save: false, presession: m.Presession);
            HostBroadcast(m.Name, m.State, m.Data, m.Presession);
        }

        // ---------------------------------------------------------------- client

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
        }

        private static void Apply(string name, bool state, string data, bool presession)
        {
            Applied++;
            using (Net.Suppress()) CL_GameManager.SetGameFlag(name, state, data ?? "", save: false, presession: presession);
        }

        /// <summary>Client, after CL_GameManager.Start: drop flags loaded from this profile's save, apply host flags.</summary>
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
                    GameAccess.RebuildSessionFlagDictionary(gm);
                    CtLog.Debug($"[World] removed {removed} profile flags from the client session");
                }
            }
            catch (Exception e) { CtLog.Error("[World] client flag reset", e); }
            foreach (var m in _buffer) Apply(m.Name, m.State, m.Data, m.Presession);
            _buffer.Clear();
        }

        // ---------------------------------------------------------------- join sync

        private static void WriteSnapshot(BitWriter w)
        {
            var flags = CL_GameManager.gMan?.sessionFlags;
            int n = flags == null ? 0 : Math.Min(flags.Count, 4096);
            var valid = new List<CL_GameManager.SessionFlag>(n);
            for (int i = 0; i < n; i++)
                if (flags[i] != null && Valid(flags[i].name, flags[i].data)) valid.Add(flags[i]);
            w.WriteVarUInt((uint)valid.Count);
            foreach (var f in valid) { w.WriteString(f.name, MaxName); w.WriteBool(f.state); w.WriteString(f.data ?? "", MaxData); }
        }

        private static void ReadSnapshot(BitReader r)
        {
            uint n = r.ReadVarUInt();
            if (n > 4096) return;
            for (uint i = 0; i < n && !r.Overflow; i++)
            {
                var m = new FlagSetMsg { Name = r.ReadString(MaxName), State = r.ReadBool(), Data = r.ReadString(MaxData) };
                if (!Valid(m.Name, m.Data)) continue;
                if (CL_GameManager.gMan == null || !RunLifecycle.ClientStarted) { _buffer.RemoveAll(b => b.Name == m.Name); _buffer.Add(m); }
                else Apply(m.Name, m.State, m.Data, false);
            }
        }
    }

    [CriticalPatch]
    [HarmonyPatch(typeof(CL_GameManager), nameof(CL_GameManager.SetGameFlag))]
    internal static class Patch_CL_GameManager_SetGameFlag
    {
        private static void Prefix(string name, bool state, string data, ref bool save, bool presession)
        {
            if (!Net.Active || CL_GameManager.gMan == null) return;
            if (Net.Suppressed) { save = false; return; } // remote-originated: never persisted locally
            if (Net.IsClient)
            {
                save = false;
                if (!string.IsNullOrEmpty(name))
                    Net.Send(new FlagRequestMsg { Name = name, State = state, Data = data ?? "", Presession = presession }, Target.Host);
            }
        }

        private static void Postfix(string name, bool state, string data, bool presession)
        {
            if (Net.IsHost && !Net.Suppressed && !string.IsNullOrEmpty(name)) FlagSync.HostBroadcast(name, state, data, presession);
        }
    }

    /// <summary>The random per-run puzzle flags are rolled by the host only (clients receive them as flags).</summary>
    [CriticalPatch]
    [HarmonyPatch(typeof(CL_GameManager), "SetupFlags")]
    internal static class Patch_CL_GameManager_SetupFlags
    {
        private static bool Prefix() => !Net.IsClient;
    }

    /// <summary>Clients: no fallback to this profile's saved flags during a host run (the host's flags are synced).</summary>
    [HarmonyPatch(typeof(CL_GameManager), nameof(CL_GameManager.HasActiveFlag))]
    internal static class Patch_CL_GameManager_HasActiveFlag
    {
        private static bool Prefix(string name, ref bool __result)
        {
            if (!Net.IsClient || !RunLifecycle.ClientFollowing || string.IsNullOrEmpty(name)) return true;
            var gm = CL_GameManager.gMan;
            var dict = gm != null && GameAccess.GM_sessionFlagDict != null ? GameAccess.GM_sessionFlagDict(gm) : null;
            if (dict == null) return true;
            __result = dict.TryGetValue(name, out var f) && f != null && f.state;
            return false;
        }
    }
}
