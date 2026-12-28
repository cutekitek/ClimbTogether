using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using ClimbTogether.Networking;
using HarmonyLib;

namespace ClimbTogether.Game.World
{
    public sealed class SessionConfig
    {
        public uint RunId;
        public int Seed;
        public string GamemodeAsset = "", GamemodeName = "";
        public List<string> Args = new List<string>();
        public List<string> ActiveSettings = new List<string>();
        public bool Hardmode, IronKnuckle, Competitive, UnlockAll;
        public float Difficulty;
        public int RunRoaches;
        public bool Continued;
        public List<string> LockerItems = new List<string>();
        public List<string> Progression = new List<string>();
        public List<string> FacilityUpgrades = new List<string>();
        public List<string> StatUnlocks = new List<string>();
        public int Experience;
        public List<(string name, bool state, string data)> PresessionFlags = new List<(string, bool, string)>();

        [NonSerialized] private HashSet<string> _settingSet, _progressionSet, _facilitySet, _statSet;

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

        public bool HasFacilityUpgrade(string facility, string upgrade)
        {
            if (_facilitySet == null) _facilitySet = new HashSet<string>(FacilityUpgrades);
            return _facilitySet.Contains(HostProgression.FacilityKey(facility, upgrade));
        }

        public bool HasStatUnlock(string key)
        {
            if (_statSet == null) _statSet = new HashSet<string>(StatUnlocks);
            return key != null && _statSet.Contains(key);
        }

        internal void SetFacilityUpgrades(List<string> upgrades)
        {
            FacilityUpgrades = upgrades ?? new List<string>();
            _facilitySet = null;
        }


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
            w.WriteBool(Continued);
            WriteStrings(w, LockerItems);
            WriteStrings(w, Progression);
            WriteStrings(w, FacilityUpgrades);
            WriteStrings(w, StatUnlocks);
            w.WriteVarInt(Experience);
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
            c.Continued = r.ReadBool();
            c.LockerItems = ReadStrings(r);
            c.Progression = ReadStrings(r);
            c.FacilityUpgrades = ReadStrings(r);
            c.StatUnlocks = ReadStrings(r);
            c.Experience = r.ReadVarInt();
            uint n = r.ReadVarUInt();
            if (n > 256) { r.MarkOverflow(); n = 0; }
            for (uint i = 0; i < n && !r.Overflow; i++) c.PresessionFlags.Add((r.ReadString(128), r.ReadBool(), r.ReadString(512)));
            return c;
        }

        internal static void WriteStrings(BitWriter w, List<string> list)
        {
            int n = list == null ? 0 : Math.Min(list.Count, 1024);
            w.WriteVarUInt((uint)n);
            for (int i = 0; i < n; i++) w.WriteString(list[i] ?? "", 128);
        }

        internal static List<string> ReadStrings(BitReader r)
        {
            uint n = r.ReadVarUInt();
            var list = new List<string>();
            if (n > 1024) { r.MarkOverflow(); return list; }
            for (uint i = 0; i < n && !r.Overflow; i++) list.Add(r.ReadString(128));
            return list;
        }


        internal static SessionConfig CaptureBeforeInit(CL_GameManager gm)
        {
            var c = new SessionConfig();
            try
            {
                var mode = CL_GameManager.gamemode != null ? CL_GameManager.gamemode : gm != null ? gm.defaultGamemode : null;
                if (mode != null) { c.GamemodeAsset = mode.name; c.GamemodeName = mode.gamemodeName; }
                var args = WorldAccess.GamemodeArgs;
                if (args != null) c.Args.AddRange(args);
                if (CL_GameManager.presessionFlags != null)
                    foreach (var f in CL_GameManager.presessionFlags)
                        if (f != null) c.PresessionFlags.Add((f.name, f.state, f.data));
            }
            catch (Exception e) { CtLog.Error("[World] SessionConfig capture (pre)", e); }
            return c;
        }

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
                    var ids = save.GetActiveSettingsAsStringList(GamemodeName);
                    if (ids != null) ActiveSettings.AddRange(ids);
                }
                RunSettings.Stamp(ActiveSettings);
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
                HostProgression.CaptureFacilities(FacilityUpgrades);
                HostProgression.CaptureStatUnlocks(StatUnlocks);
                Experience = CL_ProgressionManager.playerExperience;
            }
            catch (Exception e) { CtLog.Error("[World] SessionConfig capture (post)", e); }
        }

        private static FieldInfo _unlockState;

        private static void CaptureProgression(List<string> into)
        {
            var dict = WorldAccess.ProgressionDict;
            if (dict == null) return;
            foreach (DictionaryEntry kv in dict)
            {
                if (kv.Value == null) continue;
                if (_unlockState == null) _unlockState = AccessTools.Field(kv.Value.GetType(), "state");
                if (_unlockState != null && _unlockState.GetValue(kv.Value) is bool b && b) into.Add((string)kv.Key);
            }
        }

        public override string ToString() =>
            $"run {RunId} seed {Seed} mode {GamemodeName}({GamemodeAsset}) args[{Args.Count}] settings[{string.Join(",", ActiveSettings)}] hm={Hardmode} ik={IronKnuckle} comp={Competitive} unlockAll={UnlockAll} diff={Difficulty} prog={Progression.Count} facility={FacilityUpgrades.Count} statUnlocks={StatUnlocks.Count} xp={Experience}";
    }


    internal static class ConfigOverride
    {
        internal static SessionConfig MenuOverride;

        public static SessionConfig Active => Net.IsClient ? (RunLifecycle.ClientConfig ?? MenuOverride) : null;

        public static bool Applies(M_Gamemode gm, out SessionConfig cfg)
        {
            cfg = Active;
            return cfg != null && gm != null && gm.gamemodeName == cfg.GamemodeName;
        }
    }

    [HarmonyPatch(typeof(M_Gamemode), nameof(M_Gamemode.HasActiveSetting), new[] { typeof(string) })]
    internal static class Patch_M_Gamemode_HasActiveSetting
    {
        private static bool Prefix(M_Gamemode __instance, string id, ref bool __result)
        {
            if (!ConfigOverride.Applies(__instance, out var cfg)) return true;
            __result = cfg.HasSetting(id);
            return false;
        }
    }

    [HarmonyPatch(typeof(M_Gamemode), nameof(M_Gamemode.HasActiveSetting), new[] { typeof(string), typeof(GamemodeSetting.GamemodeSettingSaveData) }, new[] { ArgumentType.Normal, ArgumentType.Out })]
    internal static class Patch_M_Gamemode_HasActiveSettingWithData
    {
        private static bool Prefix(M_Gamemode __instance, string id, ref GamemodeSetting.GamemodeSettingSaveData settingSave, ref bool __result)
        {
            if (!ConfigOverride.Applies(__instance, out var cfg)) return true;
            __result = id != "seeded" && cfg.HasSetting(id);
            settingSave = new GamemodeSetting.GamemodeSettingSaveData { id = id, state = __result, data = new List<string>() };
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
