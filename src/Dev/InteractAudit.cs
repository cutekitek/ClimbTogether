using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Dev
{
    /// <summary>
    /// Dev action <c>interactaudit</c>: every interactive MonoBehaviour type of the game (anything a player can use, grab,
    /// press, ride, carry, break, open or trigger) with where it occurs: level prefabs (395, by level), the asset
    /// database (entity / item prefabs and every other prefab list), gamemode objects, and the scene that is loaded now
    /// (e.g. the Developer Playground MX_Playground). Written to ct-logs/interactaudit.tsv (one row per type) and
    /// ct-logs/interactaudit-levels.txt (type -> levels). The sync owner per type is filled in docs/analysis/09.
    /// </summary>
    internal static class InteractAudit
    {
        /// <summary>UT_* / misc types that a player uses or that react to players (from the decompiler inventory).</summary>
        private static readonly HashSet<string> Extra = new HashSet<string>
        {
            "UT_TriggerZone", "UT_PlayerTriggerRadius", "UT_EventZone", "UT_HandTrigger", "UT_HandDetectionZone", "UT_LookTrigger",
            "UT_HeightCheck", "UT_TriggerSpawner", "UT_TriggerEntry", "UT_TriggerGameObject", "UT_VisibilityTrigger",
            "UT_ForceZone", "UT_DamageTrigger", "UT_Fire", "UT_GooTrigger", "UT_BuffZone", "UT_GravityZone", "UT_SwimZone",
            "UT_Water", "UT_SoftParentZone", "UT_RainZone", "UT_Heater", "UT_GooSpeedZone",
            "UT_Damage", "UT_Damage_Passthrough", "UT_DamagePlayer", "UT_DamageSurface", "UT_InstantDeath", "UT_Explosion",
            "UT_ShatterProp", "UT_GooDoorBreak", "UT_GooTakeover", "UT_GooController",
            "UT_Platform", "UT_PathMover", "UT_MovingGeometry", "UT_Spline_ArrayMover", "UT_Teleport", "UT_SeamlessTeleporter",
            "UT_Portal", "UT_PlayerForceMover", "UT_PlayerTakeOver", "UT_CameraTakeover", "UT_AddForceToPlayer",
            "UT_AddItemsToPlayer", "UT_ItemDetector", "UT_ItemDumper", "UT_InventoryChecker", "UT_ShimmerHold",
            "UT_PerkGiver", "UT_PerkHolder", "UT_BadgeGiver", "UT_CosmeticSetter", "UT_BuffPlayer",
            "UT_ObjectSpawner", "UT_RadiusSpawner", "UT_SpawnEntity", "UT_SpawnEntityByID", "UT_SpawnTableSpawner", "UT_SPT_Spawner",
            "UT_MeshFaceSpawner", "UT_SpawnChance", "UT_RandomChildActivator",
            "UT_ChamberLoader", "UT_BranchGenerator", "UT_CheckpointController", "UT_TravelDistanceCheckpoint", "UT_RaceController",
            "UT_SecuritySystemController", "UT_RoachBankReader", "UT_RoachCounter", "UT_FacilityUpgrade_Activator",
            "UT_ScreenShake", "UT_FadeController", "UT_GameStateController", "UT_LightGroupController", "UT_ToggleEpilepsy",
            "UT_Timer", "UT_RandomTimer", "UT_Counter", "UT_DrainingCounter", "UT_Gate_And", "UT_EventController",
            "UT_SimpleAnimatorController", "UT_LookatPlayer", "UT_GantryTurret_Controller", "UT_ProceduralHandholdGenerator",
            "CL_Lamp", "Item_Object", "Pusheable", "OS_Computer_Interface", "OS_FloppyReader", "FX_ZoneAnim_Lightning", "FX_Zone",
            "FX_Glass", "CH_RoachCollector", "Event_Cold", "Event_HerDomain", "TheClamberer", "M_Chamber",
        };

        private sealed class Row
        {
            public Type Type;
            public int LevelCount, LevelPrefabs, AssetCount, Scene, Gamemode;
            public readonly HashSet<string> Levels = new HashSet<string>();
            public readonly HashSet<string> Assets = new HashSet<string>();
            public string Kind;
        }

        private static string KindOf(Type t)
        {
            if (typeof(CL_Handhold).IsAssignableFrom(t)) return "handhold";
            if (typeof(CL_Prop).IsAssignableFrom(t)) return "prop";
            if (typeof(Item_Object).IsAssignableFrom(t)) return "item";
            if (typeof(Clickable).IsAssignableFrom(t)) return "clickable";
            if (typeof(Activatable).IsAssignableFrom(t)) return "activatable";
            if (t.Name.StartsWith("ENV_")) return "env";
            if (t.Name.StartsWith("VEH_")) return "vehicle";
            if (typeof(SaveableObject).IsAssignableFrom(t)) return "saveable";
            return "util";
        }

        private static bool Selected(Type t)
        {
            if (t == null || t.IsAbstract || !typeof(MonoBehaviour).IsAssignableFrom(t)) return false;
            if (typeof(AIGameEntity).IsAssignableFrom(t) && !t.Name.StartsWith("ENV_")) return false;   // denizens: 0.3.4 entity audit
            if (typeof(Clickable).IsAssignableFrom(t) || typeof(Activatable).IsAssignableFrom(t) || typeof(SaveableObject).IsAssignableFrom(t)) return true;
            if (typeof(CL_Handhold).IsAssignableFrom(t) || typeof(Item_Object).IsAssignableFrom(t)) return true;
            if (t.Name.StartsWith("ENV_") || t.Name.StartsWith("VEH_")) return true;
            return Extra.Contains(t.Name);
        }

        /// <summary>
        /// Dev <c>eventtargets Type[,Type...]</c>: for every instance of these component types in all level prefabs, the
        /// persistent UnityEvent calls (target type.method), aggregated with counts and example levels ->
        /// ct-logs/eventtargets.txt. Shows what a device's chain does across the whole game.
        /// </summary>
        public static string EventTargets(string typeList)
        {
            var names = new HashSet<string>(typeList.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries));
            var agg = new Dictionary<string, (int n, HashSet<string> levels)>();
            int instances = 0;
            foreach (var lvl in LevelProbe.LevelPrefabs())
                foreach (var mb in lvl.GetComponentsInChildren<MonoBehaviour>(true))
                {
                    if (mb == null || !names.Contains(mb.GetType().Name)) continue;
                    instances++;
                    for (var type = mb.GetType(); type != null && type != typeof(MonoBehaviour); type = type.BaseType)
                        foreach (var f in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                        {
                            if (!(f.GetValue(mb) is UnityEngine.Events.UnityEventBase ev)) continue;
                            for (int i = 0; i < ev.GetPersistentEventCount(); i++)
                            {
                                var t = ev.GetPersistentTarget(i);
                                string key = $"{mb.GetType().Name}.{f.Name} -> {(t == null ? "null" : t.GetType().Name)}.{ev.GetPersistentMethodName(i)}";
                                if (!agg.TryGetValue(key, out var v)) v = (0, new HashSet<string>());
                                v.n++; v.levels.Add(lvl.name);
                                agg[key] = v;
                            }
                        }
                }
            var sb = new StringBuilder($"eventtargets {typeList}: {instances} instances\n");
            foreach (var kv in agg.OrderByDescending(k => k.Value.n))
                sb.Append($"{kv.Value.n,5}  {kv.Key}   e.g. {string.Join(",", kv.Value.levels.OrderBy(x => x).Take(3))}\n");
            string file = LevelProbe.OutFile("eventtargets-" + typeList.Split(',')[0] + ".txt");
            System.IO.File.WriteAllText(file, sb.ToString());
            return $"{instances} instances, {agg.Count} distinct calls -> {file}";
        }

        public static string Run()
        {
            var rows = new Dictionary<Type, Row>();
            foreach (var t in AccessTools.GetTypesFromAssembly(typeof(M_Level).Assembly))
                if (Selected(t)) rows[t] = new Row { Type = t, Kind = KindOf(t) };

            int levels = 0;
            foreach (var lvl in LevelProbe.LevelPrefabs())
            {
                levels++;
                var inThis = new HashSet<Type>();
                foreach (var mb in lvl.GetComponentsInChildren<MonoBehaviour>(true))
                {
                    if (mb == null || !rows.TryGetValue(mb.GetType(), out var r)) continue;
                    r.LevelCount++;
                    if (inThis.Add(r.Type)) { r.LevelPrefabs++; r.Levels.Add(lvl.name); }
                }
            }

            int assetPrefabs = 0;
            var dbs = AccessTools.Field(typeof(CL_AssetManager), "databases")?.GetValue(null) as IEnumerable;
            var seenPrefab = new HashSet<GameObject>();
            if (dbs != null)
                foreach (var holder in dbs)
                {
                    var db = AccessTools.Field(holder.GetType(), "database")?.GetValue(holder) as WKAssetDatabase;
                    if (db == null) continue;
                    foreach (var f in typeof(WKAssetDatabase).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                    {
                        if (!(f.GetValue(db) is IEnumerable list) || f.FieldType == typeof(string)) continue;
                        foreach (var o in list)
                        {
                            var go = o as GameObject ?? (o as Component)?.gameObject;
                            if (go == null || !seenPrefab.Add(go)) continue;
                            assetPrefabs++;
                            foreach (var mb in go.GetComponentsInChildren<MonoBehaviour>(true))
                                if (mb != null && rows.TryGetValue(mb.GetType(), out var r)) { r.AssetCount++; r.Assets.Add(f.Name + ":" + go.name); }
                        }
                    }
                }

            foreach (var gm in Resources.FindObjectsOfTypeAll<M_Gamemode>())
                if (gm?.gamemodeObjects != null)
                    foreach (var o in gm.gamemodeObjects)
                        if (o != null)
                            foreach (var mb in o.GetComponentsInChildren<MonoBehaviour>(true))
                                if (mb != null && rows.TryGetValue(mb.GetType(), out var r)) r.Gamemode++;

            foreach (var mb in UnityEngine.Object.FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                if (mb != null && mb.gameObject.scene.IsValid() && rows.TryGetValue(mb.GetType(), out var r)) r.Scene++;

            var sb = new StringBuilder("kind\ttype\tbase\tlevelInstances\tlevelPrefabs\tassetInstances\tgamemodeObjects\tsceneNow\texampleLevels\texampleAssets\n");
            var lv = new StringBuilder();
            foreach (var r in rows.Values.OrderBy(r => r.Kind).ThenBy(r => r.Type.Name))
            {
                sb.Append($"{r.Kind}\t{r.Type.Name}\t{r.Type.BaseType?.Name}\t{r.LevelCount}\t{r.LevelPrefabs}\t{r.AssetCount}\t{r.Gamemode}\t{r.Scene}\t")
                  .Append(string.Join(",", r.Levels.OrderBy(x => x).Take(4))).Append('\t')
                  .Append(string.Join(",", r.Assets.OrderBy(x => x).Take(4))).Append('\n');
                if (r.Levels.Count > 0) lv.Append(r.Type.Name).Append(": ").Append(string.Join(", ", r.Levels.OrderBy(x => x))).Append('\n');
            }
            string file = LevelProbe.OutFile("interactaudit.tsv");
            System.IO.File.WriteAllText(file, sb.ToString());
            System.IO.File.WriteAllText(LevelProbe.OutFile("interactaudit-levels.txt"), lv.ToString());
            int used = rows.Values.Count(r => r.LevelCount + r.AssetCount + r.Gamemode + r.Scene > 0);
            return $"{rows.Count} interactive types ({used} placed somewhere) over {levels} level prefabs, {assetPrefabs} asset prefabs -> {file}";
        }
    }
}
