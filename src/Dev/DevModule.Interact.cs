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
        private static bool RunInteract(string action, string[] parts, ENT_Player player)
        {
            switch (parts[0])
            {
                case "pickup":
                {
                    Item_Object best = null; float bd = 6f * 6f;
                    foreach (var io in UnityEngine.Object.FindObjectsByType<Item_Object>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                    {
                        if (io == null || !io.CanPickup() || io.itemData == null) continue;
                        float d = (io.transform.position - player.transform.position).sqrMagnitude;
                        if (d < bd) { bd = d; best = io; }
                    }
                    if (best == null) { CtLog.Warn("[Dev] no item within 6 m"); return true; }
                    StaticIds.TryGet(best.transform, out var sid);
                    var ni = best.GetComponent<NetObject>();
                    string itemName = best.itemData.itemName;
                    Inventory.instance.AddItemToHand(best.itemData, player.hands[0]);
                    CtLog.Info($"[Dev] pickup '{itemName}' id={(ni != null ? ni.Id.ToString() : sid.ToString())} (local accept; host arbitrates)");
                    break;
                }
                case "inventory":
                {
                    var names = new System.Collections.Generic.List<string>();
                    foreach (var h in player.hands) { var it = h != null ? h.GetHandItem() : null; if (it != null) names.Add(it.name); }
                    CtLog.Info("[Dev] hands: " + (names.Count == 0 ? "empty" : string.Join(", ", names)));
                    break;
                }
                case "tpitem":
                {
                    Item_Object best = null; float bd = float.MaxValue;
                    foreach (var io in UnityEngine.Object.FindObjectsByType<Item_Object>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                    {
                        if (io == null || !io.CanPickup() || io.itemData == null || io.GetComponent<NetObject>() == null) continue;
                        float d = (io.transform.position - player.transform.position).sqrMagnitude;
                        if (d < bd) { bd = d; best = io; }
                    }
                    if (best == null) { CtLog.Warn("[Dev] no synced item in active levels"); return true; }
                    player.Teleport(best.transform.position + Vector3.up * 0.8f);
                    CtLog.Info($"[Dev] teleported to item '{best.itemData.itemName}' id={best.GetComponent<NetObject>().Id} ({Mathf.Sqrt(bd):F1} m away)");
                    break;
                }
                case "vend":
                {
                    ENV_VendingMachine_Slot best = null; float bd = 8f * 8f;
                    foreach (var sl in UnityEngine.Object.FindObjectsByType<ENV_VendingMachine_Slot>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                    {
                        float d = (sl.transform.position - player.transform.position).sqrMagnitude;
                        if (d < bd) { bd = d; best = sl; }
                    }
                    if (best == null) { CtLog.Warn("[Dev] no vending slot within 8 m"); return true; }
                    int before = CL_GameManager.runRoaches;
                    best.Interact();
                    CtLog.Info($"[Dev] pressed vending slot '{best.name}' roaches {before} -> {CL_GameManager.runRoaches} (local view)");
                    break;
                }
                case "roaches":
                    CtLog.Info($"[Dev] roaches: run={CL_GameManager.runRoaches}");
                    break;
                case "gantryshock":
                {
                    DEN_GantryTurret g = null; float bd = float.MaxValue;
                    foreach (var t in UnityEngine.Object.FindObjectsByType<DEN_GantryTurret>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                    {
                        float d = (t.transform.position - player.transform.position).sqrMagnitude;
                        if (d < bd) { bd = d; g = t; }
                    }
                    NetPlayer victim = null;
                    foreach (var np in PlayerRegistry.All) if (!np.IsLocal && np.Alive) { victim = np; break; }
                    if (g == null || victim == null) { CtLog.Warn("[Dev] need a gantry turret and a remote player"); return true; }
                    g.transform.position = victim.Position + Vector3.up * 2f;
                    g.canShockPlayer = true;
                    int before = Game.Entities.GantryShockPatch.RemoteShocks;
                    g.ShockPlayer();
                    CtLog.Info($"[Dev] gantry shock fired over {victim.Name}: remote shocks {before} -> {Game.Entities.GantryShockPatch.RemoteShocks}");
                    break;
                }
                case "vendbuy":
                {
                    ENV_VendingMachine m = null; float bd = 8f * 8f;
                    foreach (var vm in UnityEngine.Object.FindObjectsByType<ENV_VendingMachine>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                    {
                        float d = (vm.transform.position - player.transform.position).sqrMagnitude;
                        if (d < bd) { bd = d; m = vm; }
                    }
                    if (m == null) { CtLog.Warn("[Dev] no vending machine within 8 m"); return true; }
                    int slot = parts.Length > 1 ? int.Parse(parts[1]) : 0;
                    int before = CL_GameManager.runRoaches;
                    m.Buy(slot);
                    CtLog.Info($"[Dev] vending buy slot {slot} on '{m.name}': roaches {before} -> {CL_GameManager.runRoaches} (local view; host validates)");
                    break;
                }
                case "tpseat":
                {
                    VEH_ControlSeat best = null; float bd = float.MaxValue;
                    foreach (var st in UnityEngine.Object.FindObjectsByType<VEH_ControlSeat>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                    {
                        float d = (st.transform.position - player.transform.position).sqrMagnitude;
                        if (d < bd) { bd = d; best = st; }
                    }
                    if (best == null) { CtLog.Warn("[Dev] no vehicle control seat in the loaded world"); return true; }
                    player.Teleport(best.transform.position + Vector3.up * 1.2f);
                    CtLog.Info($"[Dev] teleported to control seat '{best.name}' level {LevelSpace.LevelOf(best.transform)}");
                    break;
                }
                case "seat":
                case "unseat":
                {
                    VEH_ControlSeat best = null; float bd = 10f * 10f;
                    foreach (var st in UnityEngine.Object.FindObjectsByType<VEH_ControlSeat>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                    {
                        float d = (st.transform.position - player.transform.position).sqrMagnitude;
                        if (d < bd) { bd = d; best = st; }
                    }
                    if (best == null) { CtLog.Warn("[Dev] no control seat within 10 m"); return true; }
                    if (parts[0] == "seat") best.StartControl(); else best.EndControl();
                    StaticIds.TryGet(best.transform, out var seatId);
                    CtLog.Info($"[Dev] {parts[0]} '{best.name}' {seatId}: occupant now {Game.Interact.Vehicles.OccupantOf(seatId)} (claims {Game.Interact.Vehicles.Claims}, denials {Game.Interact.Vehicles.Denials})");
                    break;
                }
                case "census":
                {
                    string Count<T>() where T : Component
                    {
                        var found = UnityEngine.Object.FindObjectsByType<T>(FindObjectsInactive.Include, FindObjectsSortMode.None);
                        var lv = new System.Collections.Generic.SortedSet<int>();
                        foreach (var c in found) lv.Add(LevelSpace.LevelOf(c.transform));
                        return $"{typeof(T).Name}={found.Length}" + (found.Length > 0 ? "@L" + string.Join(",", lv) : "");
                    }
                    CtLog.Info($"[Dev] census ({CL_GameManager.gamemode?.name}): {Count<ENV_BearTrap>()} {Count<ENV_Rope>()} {Count<CL_Handhold_Rope>()} {Count<VEH_ControlSeat>()} {Count<VEH_Driveable>()} {Count<VEH_Crane>()} {Count<ENV_Electrifier>()} {Count<ENV_WarpFissure>()}");
                    break;
                }
                case "tprope":
                {
                    CL_Handhold_Rope best = null; float bd = float.MaxValue;
                    foreach (var r in UnityEngine.Object.FindObjectsByType<CL_Handhold_Rope>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                    {
                        float d = (r.transform.position - player.transform.position).sqrMagnitude;
                        if (d < bd) { bd = d; best = r; }
                    }
                    if (best == null) { CtLog.Warn("[Dev] no rope handhold in the loaded world"); return true; }
                    player.Teleport(best.transform.position - Vector3.up * 0.6f);
                    CtLog.Info($"[Dev] teleported to rope handhold '{best.name}' at {best.transform.position}");
                    break;
                }
                case "grabrope":
                case "ropehang":
                {
                    bool anywhere = parts[0] == "ropehang";
                    CL_Handhold_Rope best = null; float bd = anywhere ? float.MaxValue : 4f * 4f;
                    foreach (var r in UnityEngine.Object.FindObjectsByType<CL_Handhold_Rope>(anywhere ? FindObjectsInactive.Include : FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                    {
                        float d = (r.transform.position - player.transform.position).sqrMagnitude;
                        if (d < bd) { bd = d; best = r; }
                    }
                    if (best == null) { CtLog.Warn("[Dev] no rope handhold within 4 m"); return true; }
                    if (anywhere) player.Teleport(best.transform.position - Vector3.up * 0.6f);
                    var hand = player.hands[0];
                    var info = Clickable.InteractionInfo.CreateNewInfo(player, hand, "dev");
                    info.interactionPoint = best.transform.position;
                    hand.GrabHold(best.transform, best.transform.position, info);
                    best.Interact(info);
                    CtLog.Info($"[Dev] grabbed rope handhold '{best.name}'");
                    break;
                }
                case "release":
                    player.DropHang(0.5f);
                    CtLog.Info("[Dev] released holds");
                    break;
                case "branchgen":
                {
                    UT_BranchGenerator best = null; float bd = float.MaxValue;
                    foreach (var g in UnityEngine.Object.FindObjectsByType<UT_BranchGenerator>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                    {
                        if (g == null || g.branch == null || g.branch.Count == 0) continue;
                        if (parts.Length > 1 && g.name.IndexOf(parts[1], StringComparison.OrdinalIgnoreCase) < 0) continue;
                        float d = (g.transform.position - player.transform.position).sqrMagnitude;
                        if (d < bd) { bd = d; best = g; }
                    }
                    if (best == null) { CtLog.Warn("[Dev] no branch generator"); return true; }
                    var at = best.startTransform != null ? best.startTransform.position : best.transform.position;
                    player.Teleport(at + Vector3.up * 0.5f);
                    CtLog.Info($"[Dev] firing branch generator '{best.name}' level {LevelSpace.LevelOf(best.transform)} ({best.branch.Count} options, teleport={best.teleportPlayerIntoBranch} switch={best.switchToBranchAfterGenerating} deleteRoot={best.deleteRootBranch})");
                    best.Generate();
                    break;
                }
                case "branches":
                {
                    var wl = WorldLoader.instance;
                    if (wl == null) return true;
                    foreach (var b in Game.World.WorldAccess.Branches(wl))
                        CtLog.Info($"[Dev] branch {b.id}: {b.levelTracker?.Count ?? 0} levels{(b == wl.currentBranch ? " (current)" : "")} parent={(b.parentLevel != null && b.parentLevel.GetLevel() != null ? b.parentLevel.GetLevel().name : "-")}");
                    break;
                }
                case "tptrap":
                {
                    ENV_BearTrap best = null; float bd = float.MaxValue;
                    foreach (var t in UnityEngine.Object.FindObjectsByType<ENV_BearTrap>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                    {
                        float d = (t.transform.position - player.transform.position).sqrMagnitude;
                        if (d < bd) { bd = d; best = t; }
                    }
                    if (best == null) { CtLog.Warn("[Dev] no active bear trap"); return true; }
                    player.Teleport(best.transform.position + Vector3.up * 0.4f);
                    CtLog.Info($"[Dev] teleported onto bear trap '{best.name}' level {LevelSpace.LevelOf(best.transform)}");
                    break;
                }
                case "killnear":
                {
                    string want = parts.Length > 1 ? parts[1] : "Barrel";
                    GameEntity best = null; float bd = 30f * 30f;
                    foreach (var ge in UnityEngine.Object.FindObjectsByType<GameEntity>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                    {
                        if (ge == null || ge.name.IndexOf(want, StringComparison.OrdinalIgnoreCase) < 0) continue;
                        foreach (var np in PlayerRegistry.All)
                        {
                            float d = (ge.transform.position - np.Position).sqrMagnitude;
                            if (d < bd) { bd = d; best = ge; }
                        }
                    }
                    if (best == null) { CtLog.Warn("[Dev] nothing matching " + want + " near a player"); return true; }
                    CtLog.Info($"[Dev] killing '{best.name}' ({Mathf.Sqrt(bd):F1} m from nearest player)");
                    var dmg = Damageable.DamageInfo.CreateDamageInfo(9999f, "dev");
                    dmg.position = best.transform.position;
                    best.Damage(dmg);
                    break;
                }
                default:
                    return false;
            }
            return true;
        }
    }
}
