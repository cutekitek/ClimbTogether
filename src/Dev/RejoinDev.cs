using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using ClimbTogether.Game.Players;
using ClimbTogether.Game.World;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Dev
{
    /// <summary>
    /// Dev actions of the rejoin / co-op save pass (-ct-do / -ct-menu-do, reached from DevModule's default branch).
    /// Returns null for an action it does not know.
    /// <list type="bullet">
    /// <item><c>records</c>: the host's player records (one per Steam id / name) for this run.</item>
    /// <item><c>myrecord</c>: what this machine would report now (position, health, inventory summary) + restore state.</item>
    /// <item><c>giveitem Prefab [hand|bag]</c>: put a fresh item into the local player's hand 0 (default) or bag.</item>
    /// <item><c>opendoor [R]</c>: open the nearest closed door within R m (default 30) as this machine.</item>
    /// <item><c>coopsave</c>: host: write the co-op save now (what SAVE AND CLOSE does).</item>
    /// <item><c>coopcontinue [GM_Asset]</c>: host, main menu: continue the co-op save of that gamemode (default GM_Campaign).</item>
    /// <item><c>coopsaves</c>: the co-op save files and their players.</item>
    /// <item><c>spsave</c>: the single-player session saves (Sessions/*.session): size, time, SHA-256 prefix.</item>
    /// <item><c>disklives</c> / <c>addlife [capacity]</c>: the team's disk lives; add one at the local player's spot.</item>
    /// </list>
    /// </summary>
    internal static class RejoinDev
    {
        public static string Run(string[] parts, ENT_Player p)
        {
            switch (parts[0])
            {
                case "records":
                {
                    if (!Net.IsHost) return "host only";
                    var sb = new StringBuilder().Append(Rejoin.Book.Count).Append(" records");
                    foreach (var r in Rejoin.Book.All) sb.Append(" || ").Append(r);
                    return sb.ToString();
                }
                case "myrecord":
                {
                    if (p == null) return "no player";
                    var r = Rejoin.Capture(p, false);
                    return $"{r} | {Rejoin.Summarize(p)} | {Rejoin.Describe()}";
                }
                case "giveitem":
                {
                    if (p == null || parts.Length < 2) return "giveitem Prefab [hand|bag]";
                    var io = CL_AssetManager.GetItemObjectPrefab(parts[1]);
                    if (io == null)
                    {
                        var go = CL_AssetManager.GetAssetGameObject(parts[1]);
                        io = go != null ? go.GetComponent<Item_Object>() : null;
                    }
                    if (io == null) io = FindItemPrefab(parts[1]);
                    if (io == null || io.itemData == null) return "no item prefab " + parts[1];
                    var inv = Inventory.instance;
                    if (inv == null) return "no inventory";
                    var item = io.itemData.GetClone();
                    if (parts.Length > 2 && parts[2] == "bag") inv.AddItemToInventoryScreen(new Vector3(0f, 0f, 1f), item, true, false);
                    else inv.AddItemToHand(item, p.hands[0]);
                    return "gave " + io.name + " | " + Rejoin.Summarize(p);
                }
                case "opendoor":
                {
                    if (p == null) return "no player";
                    float r = parts.Length > 1 ? float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 30f;
                    UT_Door best = null; float bd = r * r;
                    foreach (var d in UnityEngine.Object.FindObjectsByType<UT_Door>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                    {
                        if (d == null || d.IsOpen() || d.locked) continue;
                        float sq = (d.transform.position - p.transform.position).sqrMagnitude;
                        if (sq < bd) { bd = sq; best = d; }
                    }
                    if (best == null) return "no closed door within " + r + " m";
                    StaticIds.TryGet(best.transform, out var id);
                    best.Open();
                    return $"opened {best.name}{id} at {best.transform.position} ({Mathf.Sqrt(bd):F1} m), now {(best.IsOpen() ? "open" : "closed")}";
                }
                case "doorsopen":   // doorsopen [R]: the open doors within R m (default everywhere) with their ids
                {
                    float r = parts.Length > 1 ? float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 1e6f;
                    var sb = new StringBuilder();
                    int open = 0, all = 0;
                    var at = p != null ? p.transform.position : Vector3.zero;
                    foreach (var d in UnityEngine.Object.FindObjectsByType<UT_Door>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                    {
                        if (d == null || (d.transform.position - at).sqrMagnitude > r * r) continue;
                        all++;
                        if (!d.IsOpen()) continue;
                        open++;
                        StaticIds.TryGet(d.transform, out var id);
                        sb.Append(d.name).Append(id).Append("; ");
                    }
                    return $"{open}/{all} doors open: {sb}";
                }
                case "coopsave": return CoopSaves.SaveNow("dev");
                case "coopcontinue": return CoopSaves.ContinueFromMenu(parts.Length > 1 ? parts[1] : "GM_Campaign");
                case "coopsaves":
                {
                    if (!Directory.Exists(CoopSaves.Dir)) return "no co-op save folder " + CoopSaves.Dir;
                    var sb = new StringBuilder(CoopSaves.Dir);
                    foreach (var f in Directory.GetFiles(CoopSaves.Dir))
                    {
                        sb.Append(" || ").Append(Path.GetFileName(f)).Append(' ').Append(new FileInfo(f).Length).Append(" B");
                        if (!f.EndsWith(".ctsave", StringComparison.OrdinalIgnoreCase)) continue;
                        try
                        {
                            var s = CoopSaveData.FromBytes(File.ReadAllBytes(f));
                            if (s == null) { sb.Append(" (unreadable)"); continue; }
                            sb.Append($" mode={s.ModeName} area={s.Area} saved={s.SavedAtUtc} host={s.HostKey} lives={s.Disks.Total} players=")
                              .Append(string.Join(" / ", s.Players.Select(x => x.Key + ":" + x.Summary)));
                        }
                        catch (Exception e) { sb.Append(" (" + e.Message + ")"); }
                    }
                    return sb.ToString();
                }
                case "spsave":
                {
                    string dir = Path.Combine(ShipmatesIO.PersistentDataPath, "Sessions");
                    if (!Directory.Exists(dir)) return "no session folder " + dir;
                    var sb = new StringBuilder(dir);
                    foreach (var f in Directory.GetFiles(dir, "*.session"))
                    {
                        var fi = new FileInfo(f);
                        string hash;
                        using (var sha = SHA256.Create()) hash = BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(f))).Replace("-", "").Substring(0, 16);
                        sb.Append(" || ").Append(fi.Name).Append(' ').Append(fi.Length).Append(" B ").Append(fi.LastWriteTimeUtc.ToString("u")).Append(" sha ").Append(hash);
                    }
                    return sb.ToString();
                }
                case "disklives": return TeamRevive.Describe() + " | " + string.Join(" / ", TeamRevive.Lives.Entries.Select(e => $"{e.Computer} x{e.Amount} L{e.Level} {e.LevelName}"));
                case "addlife":
                {
                    if (p == null) return "no player";
                    int cap = parts.Length > 1 && int.TryParse(parts[1], out var c) ? c : 1;
                    TeamRevive.LocalDiskSave("dev-" + Mathf.RoundToInt(Time.realtimeSinceStartup), cap, p.transform.position);
                    return "disk save added (" + cap + ") | " + TeamRevive.Describe();
                }
            }
            return null;
        }

        /// <summary>First item prefab of the asset databases whose name contains the fragment (as DevModule's spawnitem).</summary>
        private static Item_Object FindItemPrefab(string frag)
        {
            var dbs = HarmonyLib.AccessTools.Field(typeof(CL_AssetManager), "databases")?.GetValue(null) as System.Collections.IEnumerable;
            if (dbs == null) return null;
            foreach (var holder in dbs)
            {
                var db = HarmonyLib.AccessTools.Field(holder.GetType(), "database")?.GetValue(holder) as WKAssetDatabase;
                if (!(HarmonyLib.AccessTools.Field(typeof(WKAssetDatabase), "itemPrefabs")?.GetValue(db) is System.Collections.IEnumerable items)) continue;
                foreach (var o in items)
                {
                    var io = (o as GameObject)?.GetComponent<Item_Object>() ?? o as Item_Object;
                    if (io != null && io.name.IndexOf(frag, StringComparison.OrdinalIgnoreCase) >= 0) return io;
                }
            }
            return null;
        }
    }
}
