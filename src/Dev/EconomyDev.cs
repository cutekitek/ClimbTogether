using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using ClimbTogether.Game.Economy;
using ClimbTogether.Game.Players;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Dev
{
    /// <summary>
    /// Dev actions of the economy pass (-ct-do / -ct-menu-do, reached from DevModule's default branch). Returns null for
    /// an action it does not know.
    /// <list type="bullet">
    /// <item><c>perkdump</c>: every perk and trinket asset with its fields and modules, the gamemodes' trinket lists and
    ///   every loaded SSM_PerkChecker spawn-setting module -> <c>ct-logs/perkdump.txt</c>.</item>
    /// <item><c>giveperk idFragment [n]</c>: give the local player a perk (vanilla AddPerk; banned perks are refused).</item>
    /// <item><c>dropperk idFragment</c>: remove a perk from the local player.</item>
    /// <item><c>roachgain N</c>: AddRoaches(N) as gameplay income on this machine (client: a RoachDelta request).</item>
    /// <item><c>economy</c>: multiplier, run roaches, the host's mass/roach perk effects.</item>
    /// <item><c>perkoffers</c>: the perks the perk page could offer now (pool after the session filter).</item>
    /// <item><c>massprobe S</c>: log the death floor's speed multipliers every 2 s for S s.</item>
    /// <item><c>respawnlist</c> / <c>respawnreq peer</c> / <c>usecomputer</c> / <c>respawnapp</c> / <c>respawnpress a|close</c>: break-room
    ///   respawn (see RespawnComputer).</item>
    /// </list>
    /// </summary>
    internal static class EconomyDev
    {
        private static string LogDir
        {
            get
            {
                string dir = Path.Combine(BepInEx.Paths.BepInExRootPath, "ct-logs");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        public static string Run(string[] parts, ENT_Player p)
        {
            switch (parts[0])
            {
                case "perkdump": return PerkDump();
                case "giveperk":
                {
                    if (p == null || parts.Length < 2) return "giveperk idFragment [n]";
                    var asset = FindPerk(parts[1]);
                    if (asset == null) return "no perk matching " + parts[1];
                    int n = parts.Length > 2 && int.TryParse(parts[2], out int k) ? k : 1;
                    var got = p.AddPerk(asset, n);
                    return got != null ? $"added {asset.id} x{n} (now x{got.stackAmount})" : $"AddPerk({asset.id}) refused";
                }
                case "dropperk":
                {
                    if (p == null || parts.Length < 2) return "dropperk idFragment";
                    var perk = p.perks?.FirstOrDefault(x => x != null && x.id.IndexOf(parts[1], StringComparison.OrdinalIgnoreCase) >= 0);
                    if (perk == null) return "the player has no perk matching " + parts[1];
                    p.RemovePerk(perk.id);
                    return "removed " + perk.id;
                }
                case "roachgain":
                {
                    int n = parts.Length > 1 && int.TryParse(parts[1], out int k) ? k : 1;
                    int before = CL_GameManager.runRoaches;
                    CL_GameManager.AddRoaches(n);
                    return $"AddRoaches({n}): run roaches {before} -> {CL_GameManager.runRoaches} (local view) x{RoachIncome.CurrentMultiplierText}";
                }
                case "economy":
                    return $"run={CL_GameManager.runRoaches} | {RoachIncome.Describe()} | {SharedPerkEffectsDebug.Describe()} | {SessionBans.Describe()}";
                case "perkoffers": return PerkOffers();
                case "masstest":
                {
                    // host: "masstest DY S": the mass active DY m relative to the local player, constant speed multiplier S,
                    // rubber band off, so its climb rate only changes with the speed buffs (massprobe measures it)
                    var f = DEN_DeathFloor.instance;
                    if (f == null || p == null) return "no death mass / player";
                    var ci = System.Globalization.CultureInfo.InvariantCulture;
                    float dy = parts.Length > 1 ? float.Parse(parts[1], ci) : -150f, sm = parts.Length > 2 ? float.Parse(parts[2], ci) : 0.5f;
                    f.SetHeight(p.transform.position.y + dy);
                    f.SetActive(true);
                    f.SetSpeedMultiplier(sm);
                    f.SetRubberbandActive(false);
                    return $"mass at y {f.transform.position.y:F1} (me {p.transform.position.y:F1}) active={f.IsActive()} speedMult {sm}, rubber band off";
                }
                case "loadoutadd":
                {
                    // menu: put a trinket into the saved Campaign loadout directly (not through the picker)
                    var gm = UI.Lobby.LobbyDev.FindGamemode(parts.Length > 2 ? parts[2] : "GM_Campaign");
                    if (gm == null || StatManager.saveData == null || parts.Length < 2) return "loadoutadd TrinketName [mode]";
                    var list = StatManager.saveData.GetGamemodeTrinkets(gm.GetGamemodeName());
                    if (!list.Contains(parts[1])) list.Add(parts[1]);
                    StatManager.saveData.SetGamemodeTrinkets(gm.GetGamemodeName(), list);
                    return $"saved loadout of {gm.GetGamemodeName()}: {string.Join(",", StatManager.saveData.GetGamemodeTrinkets(gm.GetGamemodeName()))}";
                }
                case "roachtable": return RoachTable();
                case "roachcount": return RoachCount();
                case "massprobe":
                    Plugin.Instance.StartCoroutine(MassProbe(parts.Length > 1 && float.TryParse(parts[1], out float s) ? s : 20f));
                    return "probing the mass";
                case "respawnlist": return RespawnComputer.DevList();
                case "respawnreq":
                {
                    if (parts.Length < 2 || !byte.TryParse(parts[1].TrimStart('#'), out byte peer)) return "respawnreq peer";
                    return RespawnComputer.DevRequest(peer);
                }
                case "usecomputer": return RespawnComputer.DevUseNearestComputer(p);
                case "respawnapp": return RespawnComputer.DevOpenApp();
                case "respawnpress": return RespawnComputer.DevOpenApp(parts.Length > 1 ? parts[1] : "a");
            }
            return RespawnDev.Run(parts, p);   // respawn button pass: Dev/RespawnDev.cs
        }

        private static Perk FindPerk(string frag)
        {
            var db = CL_AssetManager.GetFullCombinedAssetDatabase();
            if (db?.perkAssets == null) return null;
            return db.perkAssets.FirstOrDefault(x => x != null && string.Equals(x.id, frag, StringComparison.OrdinalIgnoreCase))
                ?? db.perkAssets.FirstOrDefault(x => x != null && x.id != null && x.id.IndexOf(frag, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private static string PerkOffers()
        {
            var db = CL_AssetManager.GetFullCombinedAssetDatabase();
            if (db?.perkAssets == null) return "no database";
            var ok = db.perkAssets.Where(x => x != null && x.spawnPool != Perk.PerkPool.never && x.CanSpawn()).Select(x => x.id).ToList();
            var banned = db.perkAssets.Where(x => x != null && SessionBans.IsBannedPerk(x)).Select(x => x.id).ToList();
            return $"offerable {ok.Count}: {string.Join(",", ok)} | banned now: {string.Join(",", banned)}";
        }

        /// <summary>SPT_Roaches: every entry's prefab and its effective spawn chance on this peer now.</summary>
        private static string RoachTable()
        {
            var sb = new StringBuilder();
            foreach (var t in Resources.FindObjectsOfTypeAll<SpawnTable>())
            {
                if (t == null || t.name != "SPT_Roaches" || t.spawnList == null) continue;
                for (int i = 0; i < t.spawnList.Count; i++)
                {
                    var e = t.spawnList[i];
                    if (e == null) continue;
                    float c; try { c = e.spawnSettings.GetEffectiveSpawnChance(); } catch (Exception ex) { c = float.NaN; CtLog.Debug(ex.Message); }
                    sb.Append($"[{i}] {Fields(e, 0)} chance={c:0.###}; ");
                }
                break;
            }
            return sb.Length > 0 ? sb.ToString() : "SPT_Roaches not loaded";
        }

        /// <summary>Roaches (DEN_Roach) in the scene by prefab name, and the total.</summary>
        private static string RoachCount()
        {
            var counts = new SortedDictionary<string, int>();
            int total = 0;
            foreach (var r in UnityEngine.Object.FindObjectsByType<DEN_Roach>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (r == null) continue;
                string n = r.name.Replace("(Clone)", "").Trim();
                int sp = n.IndexOf(' '); if (sp > 0) n = n.Substring(0, sp);
                counts[n] = counts.TryGetValue(n, out int k) ? k + 1 : 1;
                total++;
            }
            return $"{total} roaches: " + string.Join(", ", counts.Select(kv => kv.Key + " x" + kv.Value)) + $" | levels {LevelSpace.Levels.Count}";
        }

        private static IEnumerator MassProbe(float seconds)
        {
            float end = Time.realtimeSinceStartup + seconds;
            while (Time.realtimeSinceStartup < end)
            {
                CtLog.Info("[Dev] massprobe: " + SharedPerkEffects.MassProbe());
                yield return new WaitForSecondsRealtime(2f);
            }
        }

        // ================================================================== dump

        private static string PerkDump()
        {
            var sb = new StringBuilder();
            var db = CL_AssetManager.GetFullCombinedAssetDatabase();
            if (db == null) return "no asset database yet";
            sb.AppendLine("== WKAssetDatabase lists");
            foreach (var f in db.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                if (f.GetValue(db) is IList l) sb.AppendLine($"  {f.Name}: {l.Count}");
            sb.AppendLine("== perks");
            if (db.perkAssets != null)
                foreach (var p in db.perkAssets)
                {
                    if (p == null) continue;
                    sb.AppendLine($"PERK {p.name} id={p.id} \"{p.title}\" type={p.perkType} pool={p.spawnPool} cost={p.cost} stack={p.canStack}/{p.stackMax}");
                    sb.AppendLine("    " + Fields(p, 3));
                    if (p.modules != null)
                        foreach (var m in p.modules)
                        {
                            sb.AppendLine($"    module {m?.GetType().Name} {Fields(m, 3)}");
                            var ad = m is PerkModule_PopupAds pa && pa.tempPrefab != null ? pa.tempPrefab.GetComponent<ENV_PopupAd>() : null;
                            if (ad != null && ad.ads != null)
                                foreach (var t in ad.ads) sb.AppendLine($"      ad {t?.name}: {Fields(t, 4)}");
                        }
                }
            sb.AppendLine("== trinkets");
            if (db.trinketAssets != null)
                foreach (var t in db.trinketAssets)
                {
                    if (t == null) continue;
                    sb.AppendLine($"{(t.isBinding ? "BINDING" : "TRINKET")} {t.name} \"{t.title}\" cost={t.cost}");
                    sb.AppendLine("    " + Fields(t, 2));
                    if (t.perksToGrant != null) foreach (var p in t.perksToGrant) if (p != null) sb.AppendLine($"    perk {p.name} id={p.id} \"{p.title}\"");
                }
            sb.AppendLine("== gamemode trinket lists");
            if (db.gamemodeAssets != null)
                foreach (var gm in db.gamemodeAssets)
                {
                    if (gm == null || gm.availableTrinkets == null) continue;
                    sb.AppendLine($"{gm.name}: trinkets=[{string.Join(",", gm.availableTrinkets.trinkets.Where(x => x != null).Select(x => x.name))}] bindings=[{string.Join(",", gm.availableTrinkets.bindings.Where(x => x != null).Select(x => x.name))}]");
                }
            sb.AppendLine("== SSM_PerkChecker modules in loaded objects");
            ScanPerkCheckers(sb);
            File.WriteAllText(Path.Combine(LogDir, "perkdump.txt"), sb.ToString());
            return "perks/trinkets -> perkdump.txt";
        }

        private static void ScanPerkCheckers(StringBuilder sb)
        {
            var asm = typeof(Perk).Assembly;
            var visited = new HashSet<object>(ReferenceEqualityComparer.Instance);
            int hits = 0, objects = 0;
            foreach (var o in Resources.FindObjectsOfTypeAll<UnityEngine.Object>())
            {
                if (o == null || !(o is ScriptableObject || o is MonoBehaviour) || o.GetType().Assembly != asm) continue;
                objects++;
                Walk(o, o.name + "(" + o.GetType().Name + ")", 0, visited, sb, ref hits, asm);
                if (hits > 400) break;
            }
            sb.AppendLine($"  ({hits} hits over {objects} objects)");
        }

        private static void Walk(object o, string path, int depth, HashSet<object> visited, StringBuilder sb, ref int hits, Assembly asm)
        {
            if (o == null || depth > 6) return;
            var t = o.GetType();
            if (!t.IsValueType && !visited.Add(o)) return;
            if (o is SSM_PerkChecker pc)
            {
                hits++;
                sb.AppendLine($"  {path}: {Fields(pc, 1)}");
                return;
            }
            if (depth > 0 && o is UnityEngine.Object) return;    // only walk into serialized plain data
            for (var ty = t; ty != null && ty.Assembly == asm; ty = ty.BaseType)
                foreach (var f in ty.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    var ft = f.FieldType;
                    if (ft.IsPrimitive || ft.IsEnum || ft == typeof(string)) continue;
                    object v; try { v = f.GetValue(o); } catch { continue; }
                    if (v == null) continue;
                    if (v is IList list)
                    {
                        int i = 0;
                        foreach (var x in list) { if (x != null && x.GetType().Assembly == asm && !(x is UnityEngine.Object)) Walk(x, path + "." + f.Name + "[" + i + "]", depth + 1, visited, sb, ref hits, asm); i++; }
                    }
                    else if (v.GetType().Assembly == asm && !(v is UnityEngine.Object)) Walk(v, path + "." + f.Name, depth + 1, visited, sb, ref hits, asm);
                }
        }

        private sealed class ReferenceEqualityComparer : IEqualityComparer<object>
        {
            public static readonly ReferenceEqualityComparer Instance = new ReferenceEqualityComparer();
            public new bool Equals(object a, object b) => ReferenceEquals(a, b);
            public int GetHashCode(object o) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o);
        }

        private static string Short(string s) => s == null ? "" : (s.Length > 80 ? s.Substring(0, 80) + "..." : s).Replace("\n", "\\n");

        internal static string Fields(object o, int depth)
        {
            if (o == null) return "";
            var sb = new StringBuilder();
            for (var ty = o.GetType(); ty != null && ty != typeof(object) && ty != typeof(ScriptableObject) && ty != typeof(UnityEngine.Object) && ty != typeof(MonoBehaviour); ty = ty.BaseType)
                foreach (var f in ty.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (f.Name == "modules" || f.Name.StartsWith("<") || f.Name == "icon" || f.Name == "iconMat" || f.Name == "perkCard" || f.Name == "perkFrame") continue;
                    object v; try { v = f.GetValue(o); } catch { continue; }
                    string s = Value(v, depth);
                    if (string.IsNullOrEmpty(s) || s == "0" || s == "False" || s == "[]" || s == "{}") continue;
                    sb.Append(f.Name).Append('=').Append(s).Append(' ');
                }
            return sb.ToString().TrimEnd();
        }

        private static string Value(object v, int depth)
        {
            switch (v)
            {
                case null: return "";
                case string s: return "\"" + Short(s) + "\"";
                case UnityEngine.Object uo: return uo == null ? "" : uo.name;
                case AnimationCurve c: return "curve(" + string.Join(",", c.keys.Select(k => $"{k.time:0.##}:{k.value:0.##}")) + ")";
                case IList list:
                    var items = new List<string>();
                    foreach (var x in list) { items.Add(Value(x, depth)); if (items.Count > 16) { items.Add("..."); break; } }
                    return "[" + string.Join(",", items) + "]";
            }
            var t = v.GetType();
            if (t.IsPrimitive || t.IsEnum) return Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture);
            if (v is Vector3 || v is Vector2 || v is Color) return v.ToString();
            if (depth > 0) return "{" + Fields(v, depth - 1) + "}";
            return t.Name;
        }
    }
}
