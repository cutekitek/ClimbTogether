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
        private static bool RunEntities(string action, string[] parts, ENT_Player player)
        {
            switch (parts[0])
            {
                case "pause":
                    CL_GameManager.gMan.Pause();
                    CtLog.Info($"[Dev] paused: timeScale={Time.timeScale}");
                    break;
                case "unpause":
                    CL_GameManager.gMan.UnPause();
                    CtLog.Info($"[Dev] unpaused: timeScale={Time.timeScale}");
                    break;
                case "time":
                    CtLog.Info($"[Dev] time: timeScale={Time.timeScale} paused={CL_GameManager.gMan.isPaused} realtime={Time.realtimeSinceStartup:F1} gameTime={Time.time:F1}");
                    break;
                case "gmopen": LobbyDev.OpenSetup(parts.Length > 1 ? parts[1] : ""); break;
                case "gmback": UI.Lobby.LobbyActions.Back(); break;
                case "gmsetting": UI.Lobby.LobbyActions.SetSetting(parts.Length > 1 ? parts[1] : "hardmode", parts.Length < 3 || parts[2] != "off"); break;
                case "gmtrinket": UI.Lobby.LobbyActions.ToggleTrinket(parts.Length > 1 ? parts[1] : ""); break;
                case "gmready": UI.Lobby.LobbyActions.PressPlay(); break;
                case "gmplay": UI.Lobby.LobbyActions.PressPlay(); break;
                case "uiclick": CtLog.Info("[Dev] uiclick " + UI.Lobby.UiClicks.Click(action.Length > 8 ? action.Substring(8) : "play")); break;
                case "gmstatus": CtLog.Info("[Dev] lobby: " + UI.Lobby.LobbyDebug.Describe()); break;
                case "gmdump": LobbyDev.Dump(); break;
                case "trinketscan": LobbyDev.TrinketScan(); break;
                case "gmperks": CtLog.Info("[Dev] perks: " + (player != null && player.perks != null ? string.Join(",", player.perks.Where(p => p != null).Select(p => p.id + "x" + p.stackAmount)) : "no player")); break;
                case "menu":
                    UI.MultiplayerMenu.Toggle();
                    CtLog.Info("[Dev] multiplayer menu open=" + UI.MultiplayerMenu.IsOpen);
                    break;
                case "targets":
                {
                    CtLog.Info("[Dev] targets: " + EntityProbe.Targets(player.transform.position, parts.Length > 1 ? float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 80f));
                    break;
                }
                case "barnacles":
                    CtLog.Info("[Dev] barnacles:" + EntityProbe.Barnacles(player.transform.position,
                        parts.Length > 1 ? float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 80f));
                    break;
                case "tpbarnacle":
                    CtLog.Info("[Dev] " + EntityProbe.TeleportToBarnacle(player));
                    break;
                case "hittongue":
                    CtLog.Info("[Dev] " + EntityProbe.HitGrabbingTongue(player,
                        parts.Length > 1 ? float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 1f));
                    break;
                case "cleargrapple":
                    CtLog.Info("[Dev] " + EntityProbe.ClearGrapple(player));
                    break;
                case "scissorsinfo":
                    CtLog.Info("[Dev] scissors: " + EntityProbe.ScissorsInfo());
                    break;
                case "throwscissors":
                    CtLog.Info("[Dev] " + EntityProbe.ThrowScissors(player));
                    break;
                case "projectiles":
                    CtLog.Info("[Dev] projectiles:" + EntityProbe.Projectiles(player.transform.position,
                        parts.Length > 1 ? float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 120f));
                    break;
                case "turrets":
                    CtLog.Info("[Dev] turrets:" + EntityProbe.Turrets(player.transform.position,
                        parts.Length > 1 ? float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 60f));
                    break;
                case "tpturret":
                    CtLog.Info("[Dev] " + EntityProbe.TeleportToTurret(player));
                    break;
                case "grabturret":
                    CtLog.Info("[Dev] " + EntityProbe.GrabTurret(player));
                    break;
                case "dropturret":
                    CtLog.Info("[Dev] " + EntityProbe.DropTurret(player));
                    break;
                case "turretoff":
                    CtLog.Info("[Dev] " + EntityProbe.TurretOff(player));
                    break;
                case "turn":
                    CtLog.Info("[Dev] " + EntityProbe.Turn(player,
                        parts.Length > 1 ? float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 90f));
                    break;
                case "vents":
                    CtLog.Info("[Dev] vents:" + EntityProbe.Vents(player.transform.position,
                        parts.Length > 1 ? float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 120f));
                    break;
                case "tpvent":
                    CtLog.Info("[Dev] " + EntityProbe.TeleportToVent(player,
                        parts.Length > 1 ? float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 6f,
                        parts.Length > 2 ? float.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture) : 0f));
                    break;
                case "hitvent":
                    CtLog.Info("[Dev] " + EntityProbe.HitVent(player,
                        parts.Length > 1 ? float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 1f,
                        parts.Length > 2 && parts[2] == "grab"));
                    break;
                case "lookvent":
                case "lookaway":
                    CtLog.Info("[Dev] " + EntityProbe.LookAtVent(player, parts[0] == "lookaway"));
                    break;
                case "interactscan":
                    CtLog.Info("[Dev] interactscan: " + EntityProbe.InteractScan());
                    break;
                case "eventscan":
                    CtLog.Info("[Dev] eventscan: " + EntityProbe.EventScan(parts.Length > 1 ? parts[1] : "GantryTurret"));
                    break;
                case "ents":
                    CtLog.Info("[Dev] ents:" + EntityProbe.Ents(parts.Length > 1 ? parts[1] : "", player.transform.position));
                    break;
                case "pickupent":
                    CtLog.Info("[Dev] " + EntityProbe.PickupEntity(player, parts.Length > 1 ? parts[1] : "SlugGrub", parts.Length > 2 && parts[2] == "tp"));
                    break;
                case "pullbattery":
                    CtLog.Info("[Dev] " + EntityProbe.PullBattery(player));
                    break;
                case "grabprop":
                    CtLog.Info("[Dev] " + EntityProbe.GrabEntityProp(player));
                    break;
                case "proxyinfo":
                    CtLog.Info("[Dev] proxyinfo: " + EntityProbe.ProxyInfo());
                    break;
                case "walls":
                    CtLog.Info("[Dev] walls:" + EntityProbe.Walls());
                    break;
                case "hitpart":
                    CtLog.Info("[Dev] " + EntityProbe.HitPart(player, parts.Length > 1 ? parts[1] : "Turret", parts.Length > 2 ? parts[2] : "Gun",
                        parts.Length > 3 ? float.Parse(parts[3], System.Globalization.CultureInfo.InvariantCulture) : 3f));
                    break;
                case "lookent":
                    CtLog.Info("[Dev] " + EntityProbe.LookAtEntity(player, parts.Length > 1 ? parts[1] : "Turret"));
                    break;
                case "turretstate":
                    CtLog.Info("[Dev] turretstate:" + EntityProbe.TurretState());
                    break;
                case "encounters":
                    if (parts.Length > 1) Game.Entities.EncounterZones.Enabled = parts[1] != "off";
                    CtLog.Info("[Dev] encounters: " + EntityProbe.Encounters());
                    break;
                case "carriables":
                    CtLog.Info("[Dev] carriables:" + EntityProbe.Carriables(player.transform.position,
                        parts.Length > 1 ? float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 40f));
                    break;
                case "grabmoth":
                    CtLog.Info("[Dev] " + EntityProbe.GrabMoth(player));
                    break;
                case "moths":
                    CtLog.Info("[Dev] moths:" + EntityProbe.Moths(player.transform.position));
                    break;
                case "aims":
                    CtLog.Info("[Dev] aims:" + EntityProbe.Aims(player.transform.position,
                        parts.Length > 1 ? float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 120f));
                    break;
                case "tpobj":
                {
                    string want = parts.Length > 1 ? parts[1] : "UT_Door";
                    MonoBehaviour best = null; float bd = float.MaxValue;
                    foreach (var c in UnityEngine.Object.FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                    {
                        if (c == null || c.GetType().Name != want) continue;
                        float d = (c.transform.position - player.transform.position).sqrMagnitude;
                        if (d < bd) { bd = d; best = c; }
                    }
                    if (best == null) { CtLog.Warn("[Dev] no active " + want); return true; }
                    var dest = best.transform.position + best.transform.forward * 2f + Vector3.up * 1f;
                    player.Teleport(dest);
                    StaticIds.TryGet(best.transform, out var sid);
                    CtLog.Info($"[Dev] teleported near {want} '{best.name}' {sid} at {best.transform.position} (level {LevelSpace.LevelOf(best.transform)})");
                    break;
                }
                default:
                    return false;
            }
            return true;
        }
    }
}
