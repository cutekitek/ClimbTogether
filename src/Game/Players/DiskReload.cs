using System;
using System.Collections;
using System.Collections.Generic;
using ClimbTogether.Game.Entities;
using ClimbTogether.Game.World;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.Players
{
    internal static class DiskReload
    {
        private sealed class Snapshot
        {
            public string Computer;
            public M_Level.SaveData Level;
            public List<WorldLoader.BranchInfo.LevelId> Chain;
            public Vector3 Local;
            public float LocalYaw;
            public float GooRelative;
            public bool GooActive = true, GooObject = true;
            public float GooSpeed = -1f, GooSpeedMult = 1f;
        }

        public const float LoadTimeout = 90f;
        public const float RespawnWait = 30f;

        private static readonly Dictionary<string, Snapshot> _snaps = new Dictionary<string, Snapshot>();
        public static bool Running { get; private set; }
        public static int Captures, Reloads, Failures;
        public static string Last = "-";

        private static int _gen;

        internal static void Reset() { _snaps.Clear(); Abort("run reset"); }

        internal static void Abort(string why)
        {
            _gen++;
            if (!Running) return;
            Running = false;
            CtLog.Info("[Saves] world reload abandoned: " + why);
        }

        internal static void Capture(string computer, ushort level, Vector3 local, float localYaw, float gooRelative)
        {
            if (!Net.IsHost || string.IsNullOrEmpty(computer)) return;
            try
            {
                var wl = WorldLoader.instance;
                if (wl == null || !LevelSpace.TryGetLevel(level, out var root) || root == null)
                {
                    CtLog.Warn($"[Saves] disk save at '{computer}': level {level} is not loaded on the host; a team revive will fall back to the next break room");
                    return;
                }
                var ml = root.GetComponent<M_Level>();
                var li = ml != null ? LevelChain.FindLevelInfo(wl, ml) : null;
                var ids = li?.branch != null && WorldAccess.BI_levelIDs != null ? WorldAccess.BI_levelIDs(li.branch) : null;
                if (ml == null || ids == null)
                {
                    CtLog.Warn($"[Saves] disk save at '{computer}': no branch for level {level}; a team revive will fall back to the next break room");
                    return;
                }
                var mine = WorldAccess.LI_levelID?.Invoke(li);
                int start = mine != null ? ids.IndexOf(mine) : -1;
                if (start < 0) start = ids.FindIndex(x => x != null && x.level == ml.levelName);
                var chain = new List<WorldLoader.BranchInfo.LevelId>();
                if (start >= 0)
                    for (int i = start; i < ids.Count; i++)
                        if (ids[i] != null) chain.Add(new WorldLoader.BranchInfo.LevelId { id = ids[i].id, level = ids[i].level, region = ids[i].region, subRegion = ids[i].subRegion });

                var data = M_Level.SaveData.GetSave(ml);
                data.playerRespawnLevel = false;
                data.playerRespawnPositionRelativeToLevel = local;
                if (data.activeStates == null) data.activeStates = new List<string>();
                data.activeStates.Add("onDiskReload");
                data.activeStates.Add("onLoad");

                var s = new Snapshot { Computer = computer, Level = data, Chain = chain, Local = local, LocalYaw = localYaw, GooRelative = Mathf.Min(gooRelative, -8f) };
                var f = DEN_DeathFloor.instance;
                if (f != null)
                {
                    s.GooActive = MassNet.Active(f);
                    s.GooObject = MassGate.ObjectActive;
                    s.GooSpeed = f.speed;
                    s.GooSpeedMult = MassNet.SpeedMult(f);
                }
                _snaps[computer] = s;
                Captures++;
                CtLog.Info($"[Saves] world snapshot for '{computer}': level {data.levelName} ({data.regionName}/{data.subregionName}) seed {data.seed}, {chain.Count} levels from there, respawn at {local}, mass {s.GooRelative:0.0} m below (active {s.GooActive}, object {s.GooObject}, speed {s.GooSpeed:0.###} x{s.GooSpeedMult:0.##})");
            }
            catch (Exception e) { CtLog.Error("[Saves] world snapshot at the save computer", e); }
        }

        internal static bool TryBegin(string computer)
        {
            if (!Net.IsHost || Running || computer == null || !_snaps.TryGetValue(computer, out var s)) return false;
            if (WorldLoader.instance == null || !WorldLoader.initialized) return false;
            if (CL_AssetManager.GetLevelAsset(s.Level.levelName) == null) { CtLog.Warn($"[Saves] level asset {s.Level.levelName} missing: no world reload"); return false; }
            Running = true;
            DeathFlow.HoldTeamRevive(LoadTimeout + RespawnWait + 15f);
            Plugin.Instance.StartCoroutine(Run(s, ++_gen));
            return true;
        }

        private static IEnumerator Run(Snapshot s, int gen)
        {
            float t0 = Time.realtimeSinceStartup;
            var wl = WorldLoader.instance;
            Notices.Broadcast($"Reloading the world from the save at '{s.Computer}'...");
            ParkMass();
            try { CL_EventManager.StopAllEvents(); } catch (Exception e) { CtLog.Warn("[Saves] stopping events for the reload: " + e.Message); }

            var holder = CL_AssetManager.GetLevelAsset(s.Level.levelName);
            var region = CL_AssetManager.GetRegionAsset(s.Level.regionName);
            var p = new WorldLoader.GenerationParameters
            {
                generationType = s.Chain.Count > 0 ? WorldLoader.GenerationParameters.GenerationType.saveLoad : WorldLoader.GenerationParameters.GenerationType.generateUntilFound,
                targetLevel = holder.id,
                saveLevels = s.Chain,
                levelData = new List<M_Level.SaveData> { s.Level },
                preloadLevels = new List<M_Level.LevelAssetHolder> { holder },
                lastRegion = region,
                startRegion = region,
                setPlayerPositionToTargetLevel = false,
                flags = new List<string> { "loadtype-disk" },
            };
            CtLog.Info($"[Saves] world reload: regenerating from {s.Level.levelName} ({s.Chain.Count} saved levels)");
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

            M_Level target = FindTarget(wl, s.Level.levelName);
            ushort id = LevelSpace.NoLevel;
            while (target == null || !LevelSpace.TryGetId(target.transform, out id))
            {
                if (gen != _gen) yield break;
                if (Time.realtimeSinceStartup - t0 > LoadTimeout) { Fail(s, "the saved level never appeared"); yield break; }
                LevelChain.IndexExisting();
                yield return null;
                if (target == null) target = FindTarget(wl, s.Level.levelName);
            }

            Vector3 spot = target.transform.TransformPoint(s.Local);
            PlaceMass(spot.y + s.GooRelative, s);
            DespawnHunters();
            Reloads++;
            Last = $"'{s.Computer}' -> level {id} {target.name} in {Time.realtimeSinceStartup - t0:0.0}s";
            CtLog.Info($"[Saves] world reload done: {Last}; respawning everybody at {spot}, mass at y {spot.y + s.GooRelative:0.0}");
            DeathFlow.AssignAllDead(id, s.Local, s.LocalYaw, true);

            float t1 = Time.realtimeSinceStartup;
            while (DeathFlow.HostDeadCount > 0 && Time.realtimeSinceStartup - t1 < RespawnWait && Net.IsHost && gen == _gen) yield return null;
            if (gen != _gen) yield break;
            ReleaseMass(s);
            Running = false;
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

        private static void PlaceMass(float worldY, Snapshot s)
        {
            var f = DEN_DeathFloor.instance;
            if (f == null) return;
            var pos = f.transform.position;
            pos.y = worldY;
            f.transform.position = pos;
            if (f.setCorruptionHeight && FXManager.fxMan != null) FXManager.fxMan.corruptionHeight = worldY;
            if (s.GooSpeed >= 0f) f.speed = s.GooSpeed;
        }

        private static void ReleaseMass(Snapshot s)
        {
            if (DEN_DeathFloor.instance == null) return;
            try
            {
                MassGate.Issue(Net.LocalPeer, MassCmd.SetObjectActive, s.GooObject ? 1f : 0f, true);
                MassGate.Issue(Net.LocalPeer, MassCmd.SetSpeedMult, s.GooSpeedMult, true);
                MassGate.Issue(Net.LocalPeer, MassCmd.SetActive, s.GooActive ? 1f : 0f, true);
                CtLog.Info($"[Saves] mass released after the reload (active {s.GooActive}, object {s.GooObject}, y {DEN_DeathFloor.instance.transform.position.y:0.0}, still dead {DeathFlow.HostDeadCount})");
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

        private static void Fail(Snapshot s, string why)
        {
            Failures++;
            Running = false;
            Last = $"'{s.Computer}' failed: {why}";
            CtLog.Error("[Saves] world reload failed: " + why + "; respawning at the next break rooms instead");
            ReleaseMass(s);
            DeathFlow.AssignAllDead(0, Vector3.zero, 0f);
        }

        public static string Describe() => $"snapshots {_snaps.Count} captures {Captures} reloads {Reloads} failures {Failures}{(Running ? " RUNNING" : "")} last {Last}";
    }
}
