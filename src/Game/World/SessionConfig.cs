using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using ClimbTogether.Networking;
using HarmonyLib;

namespace ClimbTogether.Game.World
{
    /// <summary>
    /// Everything that must match on every peer before a run's world exists. The host captures it whenever a run
    /// starts (CL_GameManager.InitializeGlobals); clients apply it in memory only (static run state + getter
    /// overrides on M_Gamemode settings and SpawnSettings inputs). The player's save is never written.
    /// </summary>
    public sealed class SessionConfig
    {
        public uint RunId;
        public int Seed;
        /// <summary>M_Gamemode asset name (unique) and display gamemodeName (settings key).</summary>
        public string GamemodeAsset = "", GamemodeName = "";
        public List<string> Args = new List<string>();
        public List<string> ActiveSettings = new List<string>();
        public bool Hardmode, IronKnuckle, Competitive, UnlockAll;
        public float Difficulty;
        public int RunRoaches;
        public List<string> LockerItems = new List<string>();
        /// <summary>Names of the host's unlocked progression unlocks (SpawnSettings normalization on clients).</summary>
        public List<string> Progression = new List<string>();
        public List<(string name, bool state, string data)> PresessionFlags = new List<(string, bool, string)>();

        [NonSerialized] private HashSet<string> _settingSet, _progressionSet;

        public bool HasSetting(string id)
        {
            if (_settingSet == null) _settingSet = new HashSet<string>(ActiveSettings);
            if (id == "hardmode" && Hardmode) return true;
            if (id == "ironknuckle" && IronKnuckle) return true;
            if (id == "competitive" && Competitive) return true;
            return _settingSet.Contains(id);
        }

        public bool HasProgression(string unlock)
        {
            if (_progressionSet == null) _progressionSet = new HashSet<string>(Progression);
            return unlock != null && _progressionSet.Contains(unlock);
        }

        // ------------------------------------------------------------------ wire

        public void Write(BitWriter w)
        {
            w.WriteVarUInt(RunId);
            w.WriteInt(Seed);
            w.WriteString(GamemodeAsset ?? "", 128);
            w.WriteString(GamemodeName ?? "", 128);
            WriteStrings(w, Args);
            WriteStrings(w, ActiveSettings);
            w.WriteBool(Hardmode); w.WriteBool(IronKnuckle); w.WriteBool(Competitive); w.WriteBool(UnlockAll);
            w.WriteFloat(Difficulty);
            w.WriteVarInt(RunRoaches);
            WriteStrings(w, LockerItems);
            WriteStrings(w, Progression);
            int n = Math.Min(PresessionFlags.Count, 256);
            w.WriteVarUInt((uint)n);
            for (int i = 0; i < n; i++)
            {
                w.WriteString(PresessionFlags[i].name ?? "", 128);
                w.WriteBool(PresessionFlags[i].state);
                w.WriteString(PresessionFlags[i].data ?? "", 512);
            }
        }

        public static SessionConfig Read(BitReader r)
        {
            var c = new SessionConfig
            {
                RunId = r.ReadVarUInt(),
                Seed = r.ReadInt(),
                GamemodeAsset = r.ReadString(128),
                GamemodeName = r.ReadString(128),
                Args = ReadStrings(r),
                ActiveSettings = ReadStrings(r),
            };
            c.Hardmode = r.ReadBool(); c.IronKnuckle = r.ReadBool(); c.Competitive = r.ReadBool(); c.UnlockAll = r.ReadBool();
            c.Difficulty = r.ReadFloat();
            c.RunRoaches = r.ReadVarInt();
            c.LockerItems = ReadStrings(r);
            c.Progression = ReadStrings(r);
            uint n = r.ReadVarUInt();
            if (n > 256) n = 0;
            for (uint i = 0; i < n && !r.Overflow; i++) c.PresessionFlags.Add((r.ReadString(128), r.ReadBool(), r.ReadString(512)));
            return c;
        }

        private static void WriteStrings(BitWriter w, List<string> list)
        {
            int n = list == null ? 0 : Math.Min(list.Count, 1024);
            w.WriteVarUInt((uint)n);
            for (int i = 0; i < n; i++) w.WriteString(list[i] ?? "", 128);
        }

        private static List<string> ReadStrings(BitReader r)
        {
            uint n = r.ReadVarUInt();
            var list = new List<string>();
            if (n > 1024) return list;
            for (uint i = 0; i < n && !r.Overflow; i++) list.Add(r.ReadString(128));
            return list;
        }

        // ------------------------------------------------------------------ capture (host, any run start)

        /// <summary>Part 1, before InitializeGlobals clears the static run inputs.</summary>
        internal static SessionConfig CaptureBeforeInit(CL_GameManager gm)
        {
            var c = new SessionConfig();
            try
            {
                var mode = CL_GameManager.gamemode != null ? CL_GameManager.gamemode : gm != null ? gm.defaultGamemode : null;
                if (mode != null) { c.GamemodeAsset = mode.name; c.GamemodeName = mode.gamemodeName; }
                var args = GameAccess.GamemodeArgs;
                if (args != null) c.Args.AddRange(args);
                if (CL_GameManager.presessionFlags != null)
                    foreach (var f in CL_GameManager.presessionFlags)
                        if (f != null) c.PresessionFlags.Add((f.name, f.state, f.data));
            }
            catch (Exception e) { CtLog.Error("[World] SessionConfig capture (pre)", e); }
            return c;
        }

        /// <summary>Part 2, after InitializeGlobals: seed, settings, progression.</summary>
        internal void CaptureAfterInit()
        {
            try
            {
                if (WorldLoader.instance != null) Seed = WorldLoader.instance.seed;
                var save = StatManager.saveData;
                if (save != null && !string.IsNullOrEmpty(GamemodeName))
                {
                    Hardmode = save.IsSettingActive(GamemodeName, "hardmode");
                    IronKnuckle = save.IsSettingActive(GamemodeName, "ironknuckle");
                    Competitive = save.IsSettingActive(GamemodeName, "competitive");
                    var gmd = save.GetGameMode(GamemodeName);
                    if (gmd != null && gmd.activeSettings != null) ActiveSettings.AddRange(gmd.activeSettings);
                }
                var settings = SettingsManager.settings;
                if (settings != null)
                {
                    UnlockAll = settings.unlockAll;
                    var locker = settings.competitiveSettings?.lockerItems;
                    if (locker != null) LockerItems.AddRange(locker);
                }
                Difficulty = CL_GameManager.currentDifficulty;
                RunRoaches = CL_GameManager.runRoaches;
                CaptureProgression(Progression);
            }
            catch (Exception e) { CtLog.Error("[World] SessionConfig capture (post)", e); }
        }

        private static FieldInfo _unlockState;

        private static void CaptureProgression(List<string> into)
        {
            var dict = GameAccess.ProgressionDict;
            if (dict == null) return;
            foreach (DictionaryEntry kv in dict)
            {
                if (kv.Value == null) continue;
                if (_unlockState == null) _unlockState = AccessTools.Field(kv.Value.GetType(), "state");
                if (_unlockState != null && _unlockState.GetValue(kv.Value) is bool b && b) into.Add((string)kv.Key);
            }
        }

        public override string ToString() =>
            $"run {RunId} seed {Seed} mode {GamemodeName}({GamemodeAsset}) args[{Args.Count}] settings[{string.Join(",", ActiveSettings)}] hm={Hardmode} ik={IronKnuckle} comp={Competitive} unlockAll={UnlockAll} diff={Difficulty} prog={Progression.Count}";
    }

    // ====================================================================== client-side getter overrides

    /// <summary>
    /// While a client follows a host run, gamemode settings come from the host's <see cref="SessionConfig"/> instead
    /// of the local save. Only the run's own gamemode is affected (menus showing other modes keep local values).
    /// </summary>
    internal static class ConfigOverride
    {
        /// <summary>
        /// UI lobby (UI/Lobby): the host's settings while a client in the main menu mirrors the host's gamemode screen,
        /// so the vanilla setup screen shows them (read-only) without touching the client's save. A followed run wins.
        /// </summary>
        internal static SessionConfig MenuOverride;

        public static SessionConfig Active => Net.IsClient ? (RunLifecycle.ClientConfig ?? MenuOverride) : null;

        public static bool Applies(M_Gamemode gm, out SessionConfig cfg)
        {
            cfg = Active;
            return cfg != null && gm != null && gm.gamemodeName == cfg.GamemodeName;
        }
    }

    [HarmonyPatch(typeof(M_Gamemode), nameof(M_Gamemode.HasActiveSetting))]
    internal static class Patch_M_Gamemode_HasActiveSetting
    {
        private static bool Prefix(M_Gamemode __instance, string id, ref bool __result)
        {
            if (!ConfigOverride.Applies(__instance, out var cfg)) return true;
            __result = cfg.HasSetting(id);
            return false;
        }
    }

    [HarmonyPatch(typeof(M_Gamemode), nameof(M_Gamemode.IsHardMode))]
    internal static class Patch_M_Gamemode_IsHardMode
    {
        private static bool Prefix(M_Gamemode __instance, bool ___allowHardmode, ref bool __result)
        {
            if (!ConfigOverride.Applies(__instance, out var cfg)) return true;
            __result = ___allowHardmode && cfg.Hardmode;
            return false;
        }
    }

    [HarmonyPatch(typeof(M_Gamemode), nameof(M_Gamemode.IsIronKnuckle))]
    internal static class Patch_M_Gamemode_IsIronKnuckle
    {
        private static bool Prefix(M_Gamemode __instance, bool ___allowIronKnuckle, ref bool __result)
        {
            if (!ConfigOverride.Applies(__instance, out var cfg)) return true;
            __result = ___allowIronKnuckle && cfg.IronKnuckle;
            return false;
        }
    }

    [HarmonyPatch(typeof(M_Gamemode), nameof(M_Gamemode.IsCompetitive))]
    internal static class Patch_M_Gamemode_IsCompetitive
    {
        private static bool Prefix(M_Gamemode __instance, bool ___allowCompetitive, ref bool __result)
        {
            if (!ConfigOverride.Applies(__instance, out var cfg)) return true;
            __result = ___allowCompetitive && cfg.Competitive;
            return false;
        }
    }

    [HarmonyPatch(typeof(M_Gamemode), nameof(M_Gamemode.GetActiveSettings))]
    internal static class Patch_M_Gamemode_GetActiveSettings
    {
        private static bool Prefix(M_Gamemode __instance, ref List<GamemodeSetting> __result)
        {
            if (!ConfigOverride.Applies(__instance, out var cfg)) return true;
            var list = new List<GamemodeSetting>();
            if (__instance.gamemodeSettings != null)
                foreach (var id in cfg.ActiveSettings)
                    foreach (var s in __instance.gamemodeSettings)
                        if (s != null && s.id == id) list.Add(s);
            __result = list;
            return false;
        }
    }
}
