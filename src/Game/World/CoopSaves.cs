using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using ClimbTogether.Game.Players;
using ClimbTogether.Networking;
using ClimbTogether.UI;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ClimbTogether.Game.World
{
    public static class CoopSaves
    {
        public static bool ContinueLoading { get; private set; }
        internal static bool Writing;
        private static CoopSaveData _staged;
        private static bool _sessionLoaded;
        private static float _loadedSince = -1f, _beganAt;
        public static string LastSave = "-", LastContinue = "-";
        public static int Saves, Continues, Deletes;

        public static string Dir => Path.Combine(ShipmatesIO.PersistentDataPath, "Sessions", "ClimbTogether");
        internal static string CurrentModeName()
        {
            try { return CL_GameManager.GetGamemodeName(false, true).ToLowerInvariant(); } catch { return CL_GameManager.gamemode != null ? CL_GameManager.gamemode.name.ToLowerInvariant() : "run"; }
        }
        public static string PathFor(string modeName, bool hardmode) => Path.Combine(Dir, CoopSaveData.FileName((modeName ?? "").ToLowerInvariant(), hardmode));

        public static CoopSaveData Load(string modeName, bool hardmode)
        {
            string path = PathFor(modeName, hardmode);
            try { return File.Exists(path) ? CoopSaveData.FromBytes(File.ReadAllBytes(path)) : null; }
            catch (Exception e) { CtLog.Warn($"[Saves] reading {path}: {e.Message}"); return null; }
        }

        public static bool Exists(string modeName, bool hardmode) => File.Exists(PathFor(modeName, hardmode));


        public static string SaveNow(string why)
        {
            if (!Net.IsHost) return "only the host saves the co-op run";
            var gm = CL_GameManager.gMan;
            var p = ENT_Player.playerObject;
            if (gm == null || p == null || !RunLifecycle.HostRunActive || CL_GameManager.runHasEnded) return "no run to save";
            if (p.dead || Spectator.Active) { Toasts.Show("Can't save while you are dead"); return "refused: the host is dead"; }
            if (CL_SaveManager.instance == null) return "no CL_SaveManager";
            Rejoin.ReportNow();
            CL_SaveManager.SessionSave ss;
            Writing = true;
            try { ss = CL_SaveManager.instance.SaveSession(false, false); }
            catch (Exception e) { CtLog.Error("[Saves] vanilla SaveSession", e); ss = null; }
            finally { Writing = false; }
            if (ss == null) return "the vanilla session save failed";

            var data = new CoopSaveData
            {
                Gamemode = BaseGamemodeAsset(),
                ModeName = CurrentModeName(),
                Hardmode = CL_GameManager.IsHardmode(),
                SavedAtUtc = DateTime.UtcNow.ToString("o"),
                HostKey = Rejoin.KeyOf(Net.LocalPeer),
                Area = !string.IsNullOrEmpty(ss.saveName) ? ss.saveName
                    : Rejoin.Book.TryGet(Rejoin.KeyOf(Net.LocalPeer), out var hostRec) ? hostRec.LevelName : "",
                SessionJson = JsonUtility.ToJson(ss),
            };
            foreach (var r in Rejoin.Book.All) data.Players.Add(r.Clone());
            foreach (var e in TeamRevive.Lives.Entries) data.Disks.Entries.Add(e);
            string path = PathFor(data.ModeName, data.Hardmode);
            try
            {
                Directory.CreateDirectory(Dir);
                var bytes = data.ToBytes();
                string tmp = path + ".tmp";
                File.WriteAllBytes(tmp, bytes);
                if (File.Exists(path)) File.Copy(path, path + ".bak", true);
                if (File.Exists(path)) File.Delete(path);
                File.Move(tmp, path);
                Saves++;
                var sb = new StringBuilder();
                foreach (var r in data.Players) sb.Append("\n    ").Append(r);
                LastSave = $"{Path.GetFileName(path)} {bytes.Length} B, {data.Players.Count} players, area '{data.Area}'";
                CtLog.Info($"[Saves] co-op save written ({why}): {path} ({bytes.Length} B, mode {data.Gamemode}/{data.ModeName}, area '{data.Area}', roaches {ss.roaches}, {ss.saveStates?.Count ?? 0} save states, disk lives {data.Disks.Total}, flags {ss.sessionFlags?.Count ?? 0}); players:{sb}");
                ChatFeed.BroadcastSystem($"Run saved by {Net.GetPeer(Net.LocalPeer)?.Name ?? "the host"} ({data.Players.Count} players)");
                return "saved: " + LastSave;
            }
            catch (Exception e) { CtLog.Error("[Saves] writing the co-op save", e); return "write failed: " + e.Message; }
        }

        private static string BaseGamemodeAsset()
        {
            var gm = CL_GameManager.gMan;
            try { var b = Traverse.Create(gm).Field("baseGamemode").GetValue<M_Gamemode>(); if (b != null) return b.name; } catch { }
            return CL_GameManager.gamemode != null ? CL_GameManager.gamemode.name : "";
        }


        public static bool Stage(string modeName, bool hardmode)
        {
            var data = Load(modeName, hardmode);
            if (data == null || string.IsNullOrEmpty(data.SessionJson)) { CtLog.Info($"[Saves] no co-op save for {modeName}{(hardmode ? " (hardmode)" : "")}"); return false; }
            _staged = data;
            ContinueLoading = true;
            _sessionLoaded = false; _loadedSince = -1f; _beganAt = Time.realtimeSinceStartup;
            Rejoin.PendingContinueRecords = new List<PlayerRecord>(data.Players);
            TeamRevive.PendingLives = data.Disks;
            CtLog.Info($"[Saves] continuing the co-op save {PathFor(modeName, hardmode)} (saved {data.SavedAtUtc}, area '{data.Area}', {data.Players.Count} players, disk lives {data.Disks.Total})");
            return true;
        }

        public static string ContinueFromMenu(string gamemodeAsset)
        {
            if (!Net.IsHost) return "host only";
            var asset = CL_AssetManager.GetGamemodeAsset(string.IsNullOrEmpty(gamemodeAsset) ? "GM_Campaign" : gamemodeAsset);
            if (asset == null) return "unknown gamemode " + gamemodeAsset;
            string mode;
            try { mode = asset.GetGamemodeName(false).ToLowerInvariant(); } catch { mode = asset.name.ToLowerInvariant(); }
            bool hard = false;
            try { hard = CL_GameManager.IsHardmode(); } catch { }
            if (!Stage(mode, hard)) return "no co-op save for " + mode;
            CL_SaveManager.loadSessionSaveOnLoad = true;
            CL_GameManager.gamemode = asset;
            SceneManager.LoadScene(asset.gamemodeScene);
            return "continuing " + mode;
        }

        internal static void Cancel(string why)
        {
            if (!ContinueLoading) return;
            CtLog.Info("[Saves] co-op continue cancelled: " + why);
            ContinueLoading = false; _staged = null; Rejoin.PendingContinueRecords = null; TeamRevive.PendingLives = null;
        }

        internal static CL_SaveManager.SessionSave StagedSession()
        {
            if (!ContinueLoading || _staged == null) return null;
            try { return JsonUtility.FromJson<CL_SaveManager.SessionSave>(_staged.SessionJson); }
            catch (Exception e) { CtLog.Error("[Saves] co-op session data", e); return null; }
        }

        internal static void OnSessionLoaded() { if (ContinueLoading) { _sessionLoaded = true; CtLog.Info("[Saves] vanilla LoadSession ran with the co-op save"); } }

        internal static void Tick()
        {
            if (!ContinueLoading) return;
            if (!Net.IsHost) { Cancel("not the host any more"); return; }
            if (SceneManager.GetActiveScene().name == RunLifecycle.MenuScene && Time.realtimeSinceStartup - _beganAt > 20f) { Cancel("back in the menu"); return; }
            if (Time.realtimeSinceStartup - _beganAt > 240f) { Cancel("timeout"); return; }
            if (!_sessionLoaded || !WorldLoader.isLoaded || ENT_Player.playerObject == null) { _loadedSince = -1f; return; }
            if (_loadedSince < 0f) { _loadedSince = Time.realtimeSinceStartup; return; }
            if (Time.realtimeSinceStartup - _loadedSince < 3f) return;
            Finish();
        }

        private static void Finish()
        {
            ContinueLoading = false;
            Continues++;
            var gm = CL_GameManager.gMan;
            int flags = 0;
            if (gm?.sessionFlags != null)
                foreach (var f in gm.sessionFlags)
                    if (f != null && !string.IsNullOrEmpty(f.name)) { FlagSync.HostBroadcast(f.name, f.state, f.data, false); flags++; }
            var p = ENT_Player.playerObject;
            if (p != null && _staged != null && Rejoin.Book.TryGet(Rejoin.KeyOf(Net.LocalPeer), out var mine) && mine.Health > 0f)
                p.health = Mathf.Min(mine.Health, p.maxHealth);
            Rejoin.ResendMass();
            LastContinue = $"area '{_staged?.Area}', {_staged?.Players.Count ?? 0} records, roaches {CL_GameManager.GetRoaches()}";
            CtLog.Info($"[Saves] co-op continue loaded: {LastContinue}, {flags} flags re-sent, host {(p != null ? Rejoin.Summarize(p) : "-")}");
            _staged = null;
        }


        internal static void OnVanillaDelete(string gamemode, bool hardmode)
        {
            if (!Net.IsHost || ContinueLoading) return;
            string mode = (gamemode ?? "").ToLowerInvariant();
            string path = PathFor(mode, hardmode);
            if (!File.Exists(path)) return;
            try
            {
                string bak = path + ".deleted.bak";
                if (File.Exists(bak)) File.Delete(bak);
                File.Move(path, bak);
                Deletes++;
                CtLog.Info($"[Saves] the run is over for '{mode}' (vanilla deletes its save here): co-op save moved to {Path.GetFileName(bak)}");
            }
            catch (Exception e) { CtLog.Warn("[Saves] deleting the co-op save: " + e.Message); }
        }

        public static string Describe()
        {
            return $"saves {Saves} ({LastSave}) continues {Continues} ({LastContinue}) deletes {Deletes}{(ContinueLoading ? " CONTINUE-LOADING" : "")}";
        }
    }

    public static class CoopSavesDebug { public static string Describe() => CoopSaves.Describe() + " | " + TeamRevive.Describe(); }


    [HarmonyPatch(typeof(UT_GameStateController), nameof(UT_GameStateController.SaveRun))]
    internal static class Patch_UT_GameStateController_SaveRun
    {
        private static bool Prefix()
        {
            if (!Net.Active) return true;
            if (Net.IsHost) { CtLog.Info("[Saves] SAVE AND CLOSE: " + CoopSaves.SaveNow("pause menu")); return false; }
            Rejoin.ReportNow();
            Toasts.Show("The host saves the run. Your items stay with the host.");
            CtLog.Info("[Saves] SAVE AND CLOSE on a client: nothing written here (the host keeps this player's record)");
            return false;
        }
    }

    [HarmonyPatch(typeof(CL_SaveManager), nameof(CL_SaveManager.SessionFileExists))]
    internal static class Patch_CL_SaveManager_SessionFileExists
    {
        private static bool Prefix(string gamemode, bool hardmode, ref bool __result)
        {
            if (!Net.Active) return true;
            __result = Net.IsHost && CoopSaves.Exists(gamemode, hardmode);
            return false;
        }
    }

    [HarmonyPatch(typeof(CL_SaveManager), nameof(CL_SaveManager.GetSessionArea))]
    internal static class Patch_CL_SaveManager_GetSessionArea
    {
        private static bool Prefix(string gamemode, bool hardmode, ref string __result)
        {
            if (!Net.Active) return true;
            var d = Net.IsHost ? CoopSaves.Load(gamemode, hardmode) : null;
            __result = d != null ? d.Area + " (co-op)" : "Null";
            return false;
        }
    }

    [HarmonyPatch(typeof(CL_SaveManager), nameof(CL_SaveManager.LoadSessionFromFile))]
    internal static class Patch_CL_SaveManager_LoadSessionFromFile
    {
        private static bool Prefix(ref CL_SaveManager.SessionSave __result)
        {
            if (!Net.Active) return true;
            __result = CoopSaves.StagedSession();
            return false;
        }
    }

    [HarmonyPatch(typeof(CL_SaveManager), nameof(CL_SaveManager.LoadSession))]
    internal static class Patch_CL_SaveManager_LoadSession_Coop
    {
        private static void Postfix() { if (Net.IsHost) CoopSaves.OnSessionLoaded(); }
    }

    [HarmonyPatch(typeof(UI_GamemodeScreen), nameof(UI_GamemodeScreen.LoadGamemodeSave))]
    internal static class Patch_UI_GamemodeScreen_LoadGamemodeSave_Coop
    {
        private static readonly AccessTools.FieldRef<UI_GamemodeScreen, M_Gamemode> Base = AccessTools.FieldRefAccess<UI_GamemodeScreen, M_Gamemode>("baseGamemode");

        private static bool Prefix(UI_GamemodeScreen __instance)
        {
            if (!Net.IsHost) return true;
            var mode = Base(__instance);
            string name = mode != null ? mode.gamemodeName : "";
            bool hard = false;
            try { hard = mode != null && mode.IsHardMode(); } catch { }
            if (CoopSaves.Stage(name, hard)) return true;
            Toasts.Show("No co-op save for this mode");
            return false;
        }
    }
}
