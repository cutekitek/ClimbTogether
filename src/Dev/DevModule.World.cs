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
        private static bool RunWorld(string action, string[] parts, ENT_Player player)
        {
            switch (parts[0])
            {
                case "massscan":
                    CtLog.Info("[Dev] massscan: " + MassScan.Run(parts.Length > 1 ? parts[1] : ""));
                    break;
                case "doorgates":
                    CtLog.Info("[Dev] doorgates: " + MassScan.DoorGates());
                    break;
                case "tplevel":
                    CtLog.Info("[Dev] " + MassScan.TeleportToLevel(player, parts.Length > 1 ? parts[1] : "Interlude",
                        parts.Length > 2 ? float.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture) : 0f));
                    break;
                case "tpname":
                {
                    float dist = 2f;
                    int last = parts.Length;
                    if (parts.Length > 2 && float.TryParse(parts[parts.Length - 1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var dd)) { dist = dd; last--; }
                    string frag = parts.Length > 1 ? string.Join(" ", parts, 1, last - 1) : "SiloDoor";
                    CtLog.Info("[Dev] " + MassScan.TeleportToNamed(player, frag, dist));
                    break;
                }
                case "press":
                    CtLog.Info("[Dev] " + MassScan.Press(player, parts.Length > 1 ? parts[1] : "Prop_Button_02_Switch"));
                    break;
                case "mass":
                    CtLog.Info("[Dev] mass: " + Game.Entities.MassGate.DescribeState() + " | " + Game.Entities.MassLevels.Describe());
                    break;
                case "tpseal":
                    CtLog.Info("[Dev] " + Game.Interact.Hatches.DevGoSeal(player, parts.Length > 1 ? float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 1.2f));
                    break;
                case "pressseal":
                    CtLog.Info("[Dev] " + Game.Interact.Hatches.DevPressSeal(player));
                    break;
                case "tphatch":
                    CtLog.Info("[Dev] " + Game.Interact.Hatches.DevGoHatchTrigger(player, parts.Length > 1 ? float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 0f));
                    break;
                case "tplift":
                    CtLog.Info("[Dev] " + Game.Interact.Lifts.DevGoLift(player, parts.Length > 1 ? float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 0f));
                    break;
                case "presslift":
                    CtLog.Info("[Dev] " + Game.Interact.Lifts.DevPressLift(player));
                    break;
                case "lifts":
                    CtLog.Info("[Dev] lifts: " + Game.Interact.Lifts.Dump(player.transform.position) + " | " + Game.Interact.Lifts.Describe());
                    break;
                case "hatches":
                    CtLog.Info("[Dev] hatches: " + Game.Interact.Hatches.Dump(player.transform.position,
                        parts.Length > 1 ? float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 60f) + " | " + Game.Interact.Hatches.Describe() + " | " + Game.Interact.Doors.Describe());
                    break;
                case "cmd":
                    if (CommandConsole.instance == null) { CtLog.Warn("[Dev] no console"); break; }
                    CommandConsole.instance.ExecuteCommand(action.Substring(4), false);
                    break;
                case "saves":
                    CtLog.Info($"[Dev] saves: runHasEnded={CL_GameManager.runHasEnded} allowed={Game.World.ProgressionGuards.RunEndSaveAllowed} written={Game.World.ProgressionGuards.RunEndSaves} folder={ShipmatesIO.PersistentDataPath}");
                    break;
                case "diverscan":
                    CtLog.Info("[Dev] diverscan: " + DiverScan.Run(parts.Length > 1 ? parts[1] : ""));
                    break;
                case "diver":
                    CtLog.Info("[Dev] diver: " + Game.World.GroupTransit.Describe());
                    break;
                case "diversummon":
                    CtLog.Info("[Dev] " + GroupTransitDev.Summon());
                    break;
                case "diverboard":
                    CtLog.Info("[Dev] " + GroupTransitDev.Board(player));
                    break;
                case "diverdomain":
                    CtLog.Info("[Dev] " + GroupTransitDev.Domain(player));
                    break;
                case "diverexit":
                    CtLog.Info("[Dev] " + GroupTransitDev.Exit(player));
                    break;
                case "massoff":
                {
                    var f = DEN_DeathFloor.instance;
                    if (f == null) { CtLog.Warn("[Dev] no death mass"); break; }
                    bool scoped = Game.Entities.MassGate.EnterLocation(Networking.Net.LocalPeer);
                    try { f.SetActive(false); }
                    finally { if (scoped) Game.Entities.MassGate.ExitLocation(); }
                    CtLog.Info("[Dev] massoff: SetActive(false) from the local player's location");
                    break;
                }
                case "massstop":
                {
                    var f = DEN_DeathFloor.instance;
                    if (f == null) { CtLog.Warn("[Dev] no death mass"); break; }
                    f.SetActive(false);
                    f.SetHeight(f.transform.position.y - 200f);
                    CtLog.Info($"[Dev] mass stopped at y {f.transform.position.y:F1} active={f.IsActive()}");
                    break;
                }
                case "abyssscan":
                    CtLog.Info("[Dev] " + AbyssScan.Run());
                    break;
                case "abyss":
                    CtLog.Info("[Dev] abyss: " + AbyssScan.Runtime());
                    break;
                case "massrel":
                {
                    var f = DEN_DeathFloor.instance;
                    if (f == null) { CtLog.Warn("[Dev] no death mass"); break; }
                    float dy = parts.Length > 1 ? float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : -30f;
                    f.SetHeight(player.transform.position.y + dy);
                    f.SetActive(!(parts.Length > 2 && parts[2] == "off"));
                    f.SetSpeedMultiplier(0.02f);
                    f.SetRubberbandActive(false);
                    CtLog.Info($"[Dev] mass at y {f.transform.position.y:F1} (me {player.transform.position.y:F1}) active={f.IsActive()}");
                    break;
                }
                case "massbetween":
                    CtLog.Info("[Dev] " + AbyssScan.MassBetween(parts.Length > 1 ? float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 0.7f));
                    break;
                case "tpfloor":
                    CtLog.Info("[Dev] tpfloor: " + AbyssScan.TpFloor(player, parts.Length > 1 ? parts[1] : "Intro"));
                    break;
                case "faces":
                    CtLog.Info("[Dev] faces: " + AbyssScan.FaceDistances());
                    break;
                case "tpspot":
                    CtLog.Info("[Dev] " + RespawnDev.TeleportToRespawnSpot(player, parts.Length > 1 ? parts[1] : "Shaft_Intro"));
                    break;
                case "respawnstate":
                    CtLog.Info("[Dev] respawn: " + Game.Players.RespawnRule.Describe());
                    break;
                default:
                    return false;
            }
            return true;
        }
    }
}
