using System;
using System.Collections;
using System.Collections.Generic;
using ClimbTogether.Game.Entities;
using ClimbTogether.Game.World;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;
using SaveState = CL_SaveManager.SaveState;

namespace ClimbTogether.Game.Players
{
    internal static class DiskReload
    {
        public const float LoadTimeout = 90f;
        public const float RespawnWait = 30f;
        public const float SettleSeconds = 0.5f;
        private const int ReviveSeedShift = 7;

        private const string MassHidden = "ct-mass-hidden";

        public static bool Running { get; private set; }
        public static int Captures, Reloads, Failures;
        public static string Last = "-";

        private static int _gen;

        internal static void Abort(string why)
        {
            _gen++;
            ReloadSpot.End();
            if (!Running) return;
            Running = false;
            CtLog.Info("[Saves] world reload abandoned: " + why);
        }

        internal static bool HasWorld(SaveState disk) => disk?.levelData != null && disk.levelData.Count > 0 && !string.IsNullOrEmpty(disk.levelData[0].levelName);

        internal static Vector3 SpotOf(SaveState disk) => disk.levelData[0].playerRespawnPositionRelativeToLevel;

        internal static float GooRelative(SaveState disk) => disk.gooData != null ? Mathf.Min(disk.gooData.relativeHeight, -8f) : -30f;

        private static float YawOf(SaveState disk) => disk.playerData != null ? disk.playerData.playerRotation.eulerAngles.y : 0f;

        private static bool ShowsMass(SaveState disk) => disk.soldOutTerminals == null || !disk.soldOutTerminals.Contains(MassHidden);

        internal static SaveState Save(DiskSaveAddedMsg m, byte saver)
        {
            var disk = TeamDisks.Find(m.Computer);
            bool known = disk != null;
            if (!known)
                disk = new SaveState
                {
                    id = m.Computer, flag = "disk", type = SaveState.SaveType.disk,
                    gamemode = CL_GameManager.gamemode != null ? CL_GameManager.gamemode.name : "", playerData = new ENT_Player.SaveData(),
                };
            try
            {
                if (!Capture(disk, m, saver) && !known) disk.Save(FlagsFor(disk));
            }
            catch (Exception e)
            {
                CtLog.Error("[Saves] saving the world at the computer", e);
                if (!known) return null;
            }
            if (!known) CL_SaveManager.saveStates.Add(disk);
            return disk;
        }

        private static string[] FlagsFor(SaveState state) => new[] { "savetype:" + state.type };

        internal static bool Capture(SaveState state, DiskSaveAddedMsg m, byte saver)
        {
            var wl = WorldLoader.instance;
            var ml = wl != null && LevelSpace.TryGetLevel(m.Level, out var root) && root != null ? root.GetComponent<M_Level>() : null;
            var li = ml != null ? LevelChain.FindLevelInfo(wl, ml) : null;
            var ids = li?.branch != null && WorldAccess.BI_levelIDs != null ? WorldAccess.BI_levelIDs(li.branch) : null;
            if (ids == null)
            {
                CtLog.Warn($"[Saves] disk save at '{m.Computer}': level {m.Level} is not loaded on the host; the host's own place is saved instead");
                return false;
            }
            var mine = WorldAccess.LI_levelID?.Invoke(li);
            int start = mine != null ? ids.IndexOf(mine) : -1;
            if (start < 0) start = ids.FindIndex(x => x != null && x.level == ml.levelName);
            var chain = new List<WorldLoader.BranchInfo.LevelId>();
            if (start >= 0)
                for (int i = start; i < ids.Count; i++)
                    if (ids[i] != null) chain.Add(new WorldLoader.BranchInfo.LevelId { id = ids[i].id, level = ids[i].level, region = ids[i].region, subRegion = ids[i].subRegion });

            var level = M_Level.SaveData.GetSave(ml, FlagsFor(state));
            level.playerRespawnLevel = true;
            level.playerRespawnPositionRelativeToLevel = m.LocalPos;
            if (level.activeStates == null) level.activeStates = new List<string>();
            if (TeamDisks.IsDisk(state)) level.activeStates.Add("onDiskReload");
            level.activeStates.Add("onLoad");

            var goo = new DEN_DeathFloor.SaveData { relativeHeight = Mathf.Min(m.GooRelative, -8f), speedMult = 1f };
            bool shown = true;
            var f = DEN_DeathFloor.instance;
            if (f != null)
            {
                MassGate.ResolveFor(saver, out goo.active, out shown, out goo.speedMult);
                goo.speed = f.speed;
            }
            state.levelData = new List<M_Level.SaveData> { level };
            state.levelGenerationList = chain;
            state.gooData = goo;
            state.soldOutTerminals = shown ? null : new List<string> { MassHidden };
            state.playerTravelDistance = state.playerBestTravelDistance = Mathf.Max(0f, m.Travel);
            if (state.playerData != null) state.playerData.playerRotation = Quaternion.Euler(0f, m.LocalYaw, 0f);
            Captures++;
            CtLog.Info($"[Saves] world saved for '{m.Computer}' ({state.type}): level {level.levelName} ({level.regionName}/{level.subregionName}) seed {level.seed}, {chain.Count} levels from there, respawn at {m.LocalPos}, mass {goo.relativeHeight:0.0} m below (active {goo.active}, object {shown}, speed {goo.speed:0.###} x{goo.speedMult:0.##}), travelled {state.playerTravelDistance:0} m");
            return true;
        }

        internal static bool TryBegin(SaveState disk)
        {
            if (!Net.IsHost || Running || !HasWorld(disk)) return false;
            if (WorldLoader.instance == null || !WorldLoader.initialized) return false;
            if (CL_AssetManager.GetLevelAsset(disk.levelData[0].levelName) == null) { CtLog.Warn($"[Saves] level asset {disk.levelData[0].levelName} missing: no world reload"); return false; }
            Running = true;
            TeamRevive.ReviveCount++;
            DeathFlow.HoldTeamRevive(LoadTimeout + RespawnWait + 15f);
            Plugin.Instance.StartCoroutine(Run(disk, ++_gen));
            return true;
        }

        private static IEnumerator Run(SaveState s, int gen)
        {
            float t0 = Time.realtimeSinceStartup;
            var wl = WorldLoader.instance;
            var level = s.levelData[0];
            var chain = s.levelGenerationList ?? new List<WorldLoader.BranchInfo.LevelId>();
            Notices.Broadcast($"Reloading the world from the save at '{s.id}'...");
            ParkMass();
            try { CL_EventManager.StopAllEvents(); } catch (Exception e) { CtLog.Warn("[Saves] stopping events for the reload: " + e.Message); }

            var holder = CL_AssetManager.GetLevelAsset(level.levelName);
            var region = CL_AssetManager.GetRegionAsset(level.regionName);
            var p = new WorldLoader.GenerationParameters
            {
                generationType = chain.Count > 0 ? WorldLoader.GenerationParameters.GenerationType.saveLoad : WorldLoader.GenerationParameters.GenerationType.generateUntilFound,
                targetLevel = holder.id,
                saveLevels = chain,
                levelData = new List<M_Level.SaveData> { level },
                preloadLevels = new List<M_Level.LevelAssetHolder> { holder },
                lastRegion = region,
                startRegion = region,
                setPlayerPositionToTargetLevel = false,
                flags = new List<string> { "loadtype-disk" },
            };
            CtLog.Info($"[Saves] world reload: regenerating from {level.levelName} ({chain.Count} saved levels)");
            BranchSync.ForgetGenerator(wl);
            ReloadSpot.Expect(SpotOf(s));
            if (!RunLifecycle.SeedPicked) wl.seed += ReviveSeedShift;
            CtLog.Info($"[Saves] run seed for the new world: {wl.seed}{(RunLifecycle.SeedPicked ? " (kept: the host picked it)" : "")}");
            bool started = false;
            try { wl.RestartGenerationFromLevelList(p); started = true; }
            catch (Exception e) { CtLog.Error("[Saves] RestartGenerationFromLevelList", e); }
            if (!started) { Fail(s, "generation did not start"); yield break; }
            yield return null;
            if (gen != _gen) yield break;

            while (!WorldLoader.isLoaded || WorldAccess.WorldLoaderLoading(wl))
            {
                if (gen != _gen) yield break;
                if (Time.realtimeSinceStartup - t0 > LoadTimeout) { Fail(s, "the world never finished loading"); yield break; }
                yield return null;
            }

            M_Level target = FindTarget(wl, level.levelName);
            ushort id = LevelSpace.NoLevel;
            while (target == null || !LevelSpace.TryGetId(target.transform, out id))
            {
                if (gen != _gen) yield break;
                if (Time.realtimeSinceStartup - t0 > LoadTimeout) { Fail(s, "the saved level never appeared"); yield break; }
                LevelChain.IndexExisting();
                yield return null;
                if (target == null) target = FindTarget(wl, level.levelName);
            }

            Vector3 spot = target.transform.TransformPoint(SpotOf(s));
            PlaceMass(spot.y + GooRelative(s), s);
            DespawnHunters();
            Reloads++;
            Last = $"'{s.id}' -> level {id} {target.name} in {Time.realtimeSinceStartup - t0:0.0}s";
            CtLog.Info($"[Saves] world reload done: {Last}; respawning everybody at {spot}, mass at y {spot.y + GooRelative(s):0.0}");
            DeathFlow.AssignAllDead(id, SpotOf(s), YawOf(s), true);

            float t1 = Time.realtimeSinceStartup, settledSince = -1f;
            while (Time.realtimeSinceStartup - t1 < RespawnWait && Net.IsHost && gen == _gen)
            {
                KeepMassBelow(target, s);
                if (DeathFlow.TeamRevivePending) settledSince = -1f;
                else if (settledSince < 0f) settledSince = Time.time;
                else if (Time.time - settledSince >= SettleSeconds) break;
                yield return null;
            }
            if (gen != _gen) yield break;
            RestoreMassHeight(target, s);
            ReleaseMass(s);
            Running = false;
        }

        private static float MassHeight(M_Level target, SaveState s) => target.transform.TransformPoint(SpotOf(s)).y + GooRelative(s);

        private static void KeepMassBelow(M_Level target, SaveState s)
        {
            var f = DEN_DeathFloor.instance;
            if (f == null || target == null) return;
            float y = MassHeight(target, s);
            if (f.transform.position.y > y + 0.1f) PlaceMass(y, s);
        }

        private static void RestoreMassHeight(M_Level target, SaveState s)
        {
            var f = DEN_DeathFloor.instance;
            if (f == null || target == null) return;
            try
            {
                f.StopAllCoroutines();
                MassGate.Recentering(f) = false;
                PlaceMass(MassHeight(target, s), s);
            }
            catch (Exception e) { CtLog.Warn("[Saves] restoring the mass height: " + e.Message); }
        }

        private static M_Level FindTarget(WorldLoader wl, string levelName)
        {
            var b = wl != null ? wl.currentBranch : null;
            if (b?.levelTracker == null) return null;
            M_Level first = null;
            foreach (var li in b.levelTracker)
            {
                var l = li?.GetLevel();
                if (l == null) continue;
                if (first == null) first = l;
                var lid = WorldAccess.LI_levelID?.Invoke(li);
                if ((lid != null && lid.level == levelName) || l.levelName == levelName) return l;
            }
            return first;
        }

        private static void ParkMass()
        {
            var f = DEN_DeathFloor.instance;
            if (f == null) return;
            try
            {
                f.StopAllCoroutines();
                MassControl.Clear();
                MassGate.Issue(Net.LocalPeer, MassCmd.SetActive, 0f, true);
            }
            catch (Exception e) { CtLog.Warn("[Saves] parking the mass: " + e.Message); }
        }

        private static void PlaceMass(float worldY, SaveState s)
        {
            var f = DEN_DeathFloor.instance;
            if (f == null) return;
            var pos = f.transform.position;
            pos.y = worldY;
            f.transform.position = pos;
            if (f.setCorruptionHeight && FXManager.fxMan != null) FXManager.fxMan.corruptionHeight = worldY;
            if (s.gooData != null) f.speed = s.gooData.speed;
        }

        private static void ReleaseMass(SaveState s)
        {
            if (DEN_DeathFloor.instance == null || s.gooData == null) return;
            try
            {
                MassGate.Issue(Net.LocalPeer, MassCmd.SetObjectActive, ShowsMass(s) ? 1f : 0f, true);
                MassGate.Issue(Net.LocalPeer, MassCmd.SetSpeedMult, s.gooData.speedMult, true);
                MassGate.Issue(Net.LocalPeer, MassCmd.SetActive, s.gooData.active ? 1f : 0f, true);
                CtLog.Info($"[Saves] mass released after the reload (active {s.gooData.active}, object {ShowsMass(s)}, y {DEN_DeathFloor.instance.transform.position.y:0.0}, still dead {DeathFlow.HostDeadCount})");
            }
            catch (Exception e) { CtLog.Warn("[Saves] releasing the mass: " + e.Message); }
        }

        private static void DespawnHunters()
        {
            try { if (DEN_Teeth.instance != null) DEN_Teeth.instance.Despawn(); } catch (Exception e) { CtLog.Debug("[Saves] teeth despawn: " + e.Message); }
            foreach (var t in new[] { typeof(DEN_Face), typeof(DEN_Hunter) })
            {
                try { AccessTools.Method(t, "Despawn", Type.EmptyTypes)?.Invoke(null, null); }
                catch (Exception e) { CtLog.Debug($"[Saves] {t.Name} despawn: " + e.Message); }
            }
        }

        private static void Fail(SaveState s, string why)
        {
            Failures++;
            Running = false;
            ReloadSpot.End();
            Last = $"'{s.id}' failed: {why}";
            CtLog.Error("[Saves] world reload failed: " + why + "; respawning at the next break rooms instead");
            ReleaseMass(s);
            DeathFlow.AssignAllDead(0, Vector3.zero, 0f);
        }

        public static string Describe() => $"captures {Captures} reloads {Reloads} failures {Failures}{(Running ? " RUNNING" : "")} last {Last}";
    }
}
