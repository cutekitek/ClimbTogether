using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Text;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ClimbTogether.Dev
{
    public sealed partial class DevModule
    {
        private static bool RunItems(string action, string[] parts, ENT_Player player)
        {
            switch (parts[0])
            {
                case "doors":
                {
                    float r = parts.Length > 1 ? float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 40f;
                    var sb = new StringBuilder();
                    foreach (var d in UnityEngine.Object.FindObjectsByType<UT_Door>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                    {
                        if (d == null || (d.transform.position - player.transform.position).sqrMagnitude > r * r) continue;
                        StaticIds.TryGet(d.transform, out var id);
                        sb.Append($"{d.name}{id}:{(d.IsOpen() ? "open" : "closed")}{(d.locked ? "+locked" : "")}; ");
                    }
                    CtLog.Info($"[Dev] doors within {r} m: {sb} | {Game.Interact.Doors.Describe()}");
                    break;
                }
                case "bazaar":
                {
                    var sb = new StringBuilder();
                    int n = 0;
                    foreach (var io in UnityEngine.Object.FindObjectsByType<Item_Object>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                    {
                        if (io == null || io.itemData == null || !io.itemData.HasTag("unpurchased")) continue;
                        if ((io.transform.position - player.transform.position).sqrMagnitude > 40f * 40f) continue;
                        var ni = io.GetComponent<Game.Interact.NetItem>();
                        sb.Append($"{io.itemData.prefabName}${io.itemData.worth}@{(ni != null && ni.IsRegistered ? ni.Id.ToString() : "unsynced")}; ");
                        n++;
                    }
                    CtLog.Info($"[Dev] bazaar: {n} items for sale nearby: {sb} | {Game.Interact.Bazaar.Describe()}");
                    break;
                }
                case "status":
                    CtLog.Info("[SelfTest] " + Status());
                    break;
                case "altars":
                    CtLog.Info("[Dev] altars:" + Game.Interact.ArtifactAltar.Describe(player.transform.position));
                    break;
                case "tpaltar":
                    CtLog.Info("[Dev] " + Game.Interact.ArtifactAltar.TeleportTo(player));
                    break;
                case "takeartifact":
                    CtLog.Info("[Dev] " + Game.Interact.ArtifactAltar.Take(player, parts.Length > 1 && int.TryParse(parts[1], out int ai) ? ai : 0));
                    break;
                case "itemscan":
                    CtLog.Info("[Dev] itemscan: " + PerPlayerItemsScan.Run(parts.Length > 1 ? parts[1] : null));
                    break;
                case "ppitems":
                    CtLog.Info("[Dev] ppitems: " + Game.Interact.PerPlayerItems.Report(player.transform.position,
                        parts.Length > 1 ? float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 40f));
                    break;
                case "tpppitem":
                {
                    Item_Object best = null; float bd = float.MaxValue;
                    foreach (var io in UnityEngine.Object.FindObjectsByType<Item_Object>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                    {
                        if (io == null || io.itemData == null || io.itemData.inventory != null || !Game.Interact.PerPlayerItems.IsPerPlayer(io.itemData.prefabName)) continue;
                        if (parts.Length > 1 && io.itemData.prefabName.IndexOf(parts[1], StringComparison.OrdinalIgnoreCase) < 0) continue;
                        float d = (io.transform.position - player.transform.position).sqrMagnitude;
                        if (d < bd) { bd = d; best = io; }
                    }
                    if (best == null) { CtLog.Warn("[Dev] no per-player item in active levels"); return true; }
                    var target = best.transform.position;
                    var stand = target + Vector3.up * 0.8f;
                    for (int k = 0; k < 8; k++)
                    {
                        var d = Quaternion.Euler(0f, k * 45f, 0f) * Vector3.forward;
                        var cand = target + d * 1.6f + Vector3.up * 0.9f;
                        if (!Physics.Linecast(target + Vector3.up * 0.3f, cand, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)
                            && Physics.Raycast(cand, Vector3.down, 2.5f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)) { stand = cand; break; }
                    }
                    player.Teleport(stand);
                    var look = target - (stand + Vector3.up * 0.6f);
                    float yaw = Quaternion.LookRotation(new Vector3(look.x, 0f, look.z).sqrMagnitude > 0.01f ? new Vector3(look.x, 0f, look.z) : player.transform.forward).eulerAngles.y;
                    float pitch = Mathf.Atan2(-look.y, new Vector2(look.x, look.z).magnitude) * Mathf.Rad2Deg;
                    player.SetPlayerRotation(new Vector3(pitch, yaw, 0f));
                    CtLog.Info($"[Dev] teleported to {best.itemData.prefabName} at {best.transform.position} ({Mathf.Sqrt(bd):F1} m away, level {LevelSpace.LevelOf(best.transform)})");
                    break;
                }
                case "tptag":
                {
                    string tag = parts.Length > 1 ? parts[1] : "artifact";
                    Item_Object best = null; float bd = float.MaxValue;
                    foreach (var io in UnityEngine.Object.FindObjectsByType<Item_Object>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                    {
                        if (io == null || io.itemData == null || io.itemData.inventory != null || !io.itemData.HasTag(tag)) continue;
                        float d = (io.transform.position - player.transform.position).sqrMagnitude;
                        if (d < bd) { bd = d; best = io; }
                    }
                    if (best == null) { CtLog.Warn("[Dev] no world item tagged " + tag); break; }
                    player.Teleport(best.transform.position + Vector3.up * 0.8f);
                    CtLog.Info($"[Dev] teleported to {best.itemData.prefabName} ({tag}) {best.GetComponent<NetObject>()?.Id} at {best.transform.position}");
                    break;
                }
                case "itemorigin":
                    CtLog.Info("[Dev] itemorigin: " + PerPlayerItemsScan.Origins(player.transform.position,
                        parts.Length > 1 ? parts[1] : "", parts.Length > 2 ? float.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture) : 60f));
                    break;
                case "chamber":
                {
                    string what = parts.Length > 1 ? parts[1] : "status";
                    var l = Game.Interact.Chambers.NearestLoader(player.transform.position);
                    if (what == "enter" && l != null) l.EnterChamber();
                    else if (what == "leave" && l != null) l.LeaveChamber();
                    CtLog.Info($"[Dev] chamber {what}: loader {(l != null ? l.name + " at " + l.transform.position + (l.isActiveAndEnabled ? "" : " (inactive)") : "none")} | {Game.Interact.Chambers.Describe()} | pos {player.transform.position}");
                    break;
                }
                case "bazaarput":
                case "bazaarpress":
                case "counter":
                    CtLog.Info("[Dev] " + BazaarDev.Run(parts[0], player));
                    break;
                case "compscan":
                {
                    string res = PerPlayerItemsScan.Components(parts.Length > 1 ? parts[1] : "ENV_RoachTrader");
                    string file = System.IO.Path.Combine(BepInEx.Paths.BepInExRootPath, "ct-logs", "compscan.txt");
                    System.IO.File.AppendAllText(file, $"== {(parts.Length > 1 ? parts[1] : "ENV_RoachTrader")}{res}\n");
                    CtLog.Info($"[Dev] compscan -> {file} ({res.Split('\n').Length - 1} lines)");
                    break;
                }
                case "replacers":
                {
                    var sb = new StringBuilder();
                    var gm = CL_GameManager.gMan;
                    if (gm?.replacementScopes != null)
                        foreach (var r in gm.replacementScopes)
                            sb.Append($"{(r.replacementPrefab != null ? r.replacementPrefab.name : "null")} tags=[{string.Join(",", r.entityReplaceTags ?? new string[0])}] ignore=[{string.Join(",", r.entityIgnoreTags ?? new string[0])}] chance={r.replaceChance} onEnable={r.replaceOnEnable} disable={r.disableOnReplace}; ");
                    var perks = new System.Collections.Generic.List<string>();
                    if (player?.perks != null) foreach (var p in player.perks) if (p != null) perks.Add(p.name);
                    CtLog.Info($"[Dev] replacers ({gm?.replacementScopes?.Count ?? 0}): {sb} | perks: {string.Join(",", perks)}");
                    break;
                }
                case "bag":
                {
                    var inv = Inventory.instance;
                    var names = new System.Collections.Generic.List<string>();
                    if (inv != null)
                    {
                        foreach (var h in inv.itemHands) if (h?.currentItem != null) names.Add("hand:" + h.currentItem.prefabName);
                        foreach (var it in inv.bagItems) if (it != null) names.Add(it.prefabName);
                    }
                    CtLog.Info($"[Dev] bag ({names.Count}): {string.Join(", ", names)}");
                    break;
                }
                case "pickupall":
                {
                    int n = 0;
                    bool any = parts.Length > 1 && parts[1] == "all";
                    float pr = parts.Length > 2 ? float.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture) : 8f;
                    foreach (var io in UnityEngine.Object.FindObjectsByType<Item_Object>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                    {
                        if (io == null || io.itemData == null || io.itemData.inventory != null || !io.CanPickup()) continue;
                        if (!any && !Game.Interact.PerPlayerItems.IsPerPlayer(io.itemData.prefabName)) continue;
                        if ((io.transform.position - player.transform.position).sqrMagnitude > pr * pr) continue;
                        var ni = io.GetComponent<NetObject>();
                        CtLog.Info($"[Dev] pickupall: {io.itemData.prefabName} id={(ni != null ? ni.Id.ToString() : "-")}");
                        Inventory.instance.AddItemToHand(io.itemData, player.hands[n % 2]);
                        if (io.itemData.inventory != null) { io.gameObject.SetActive(false); n++; }
                    }
                    CtLog.Info($"[Dev] pickupall: {n} item(s) | {Game.Interact.Items.Describe()}");
                    break;
                }
                case "spawnitem":
                {
                    string pf = parts.Length > 1 ? parts[1] : "";
                    Item_Object asset = pf.Length > 0 ? CL_AssetManager.GetItemObjectPrefab(pf) : null;
                    var names = new StringBuilder();
                    if (asset == null)
                        foreach (var o in GameAssets.ItemPrefabs())
                        {
                            var io0 = o.GetComponent<Item_Object>();
                            if (io0 == null) continue;
                            names.Append(io0.name).Append(' ');
                            bool match = pf.Length == 0 ? io0 is Item_Object_Flashlight : io0.name.IndexOf(pf, StringComparison.OrdinalIgnoreCase) >= 0;
                            if (asset == null && match) asset = io0;
                        }
                    if (asset == null) { CtLog.Warn($"[Dev] no item prefab matching '{pf}'; available: {names}"); return true; }
                    pf = asset.name;
                    var fwd = player.transform.forward; fwd.y = 0f; fwd.Normalize();
                    var io = UnityEngine.Object.Instantiate(asset, player.transform.position + fwd + Vector3.up * 0.5f, Quaternion.identity, WorldLoader.GetCurrentLevelParentRoot());
                    CtLog.Info($"[Dev] spawned item {pf} at {io.transform.position}");
                    break;
                }
                default:
                    return false;
            }
            return true;
        }
    }
}
