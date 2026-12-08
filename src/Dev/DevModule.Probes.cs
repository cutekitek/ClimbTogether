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
        private static bool RunProbes(string action, string[] parts, ENT_Player player)
        {
            switch (parts[0])
            {
                case "audioprobe":
                    CtLog.Info("[Dev] " + ShotAudioProbe.Toggle(parts.Length > 1 ? parts[1] : "on"));
                    break;
                case "findtext":
                    CtLog.Info("[Dev] findtext: " + LevelProbe.FindText(action.Length > 9 ? action.Substring(9) : ""));
                    break;
                case "leveldump":
                    CtLog.Info("[Dev] leveldump: " + LevelProbe.Dump(parts.Length > 1 ? parts[1] : "", parts.Length > 2 ? parts[2] : ""));
                    break;
                case "assetdump":
                    CtLog.Info("[Dev] assetdump: " + LevelProbe.AssetDump(parts.Length > 1 ? parts[1] : ""));
                    break;
                case "interactaudit":
                    CtLog.Info("[Dev] interactaudit: " + InteractAudit.Run());
                    break;
                case "eventtargets":
                    CtLog.Info("[Dev] eventtargets: " + InteractAudit.EventTargets(parts.Length > 1 ? parts[1] : "UT_ItemInteractor"));
                    break;
                case "insertuse":
                    CtLog.Info("[Dev] insertuse: " + InteractAuditDev.InsertUse(player, action.Length > 10 ? action.Substring(10) : ""));
                    break;
                case "recharge":
                    CtLog.Info("[Dev] recharge: " + InteractAuditDev.RechargeHeld(player));
                    break;
                case "objpos":
                    CtLog.Info("[Dev] objpos: " + InteractAuditDev.ObjPos(action.Length > 7 ? action.Substring(7) : ""));
                    break;
                case "objstate":
                    CtLog.Info("[Dev] objstate: " + InteractAuditDev.ObjState(action.Length > 9 ? action.Substring(9) : ""));
                    break;
                case "objenable":
                    CtLog.Info("[Dev] objenable: " + InteractAuditDev.ObjEnable(action.Length > 10 ? action.Substring(10) : ""));
                    break;
                case "syncstats":
                    CtLog.Info($"[Dev] syncstats: {Game.Interact.WorldFxSpawns.Describe()} | {Game.Interact.ItemInserts.Describe()} | {Game.Interact.MoverPhase.Describe()}");
                    break;
                case "moverkick":
                    CtLog.Info("[Dev] moverkick:" + InteractAuditDev.MoverKick(parts.Length > 1 ? parts[1] : "Crusher"));
                    break;
                case "firezone":
                    CtLog.Info("[Dev] firezone: " + WorldFxDev.FireZone(player, parts));
                    break;
                case "fxstate":
                    CtLog.Info("[Dev] fxstate: " + WorldFxDev.FxState(parts.Length > 1 ? parts[1] : ""));
                    break;
                case "prefabdump":
                    CtLog.Info("[Dev] prefabdump: " + WorldFxDev.PrefabDump(parts.Length > 1 ? parts[1] : ""));
                    break;
                case "hitbreak":
                    CtLog.Info("[Dev] hitbreak: " + CoreDev.HitBreak(player, parts.Length > 1 ? parts[1] : "ElectricalBox", parts.Length > 2 && float.TryParse(parts[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float ha) ? ha : 1f));
                    break;
                case "zonerelayscan":
                    CtLog.Info("[Dev] zonerelayscan: " + ZoneRelayScan.Run(parts.Length > 1 ? parts[1] : ""));
                    break;
                case "boxstate":
                    CtLog.Info("[Dev] boxstate: " + CoreDev.BoxState(parts.Length > 1 ? parts[1] : "ElectricalBox"));
                    break;
                case "hitglass":
                    CtLog.Info("[Dev] hitglass: " + CoreDev.HitGlass(player, parts.Length > 1 && float.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float ga) ? ga : 5f));
                    break;
                case "glassstate":
                    CtLog.Info("[Dev] glassstate: " + CoreDev.GlassStates(player));
                    break;
                case "zwalls":
                    CtLog.Info("[Dev] walls: " + CoreDev.Walls());
                    break;
                case "tpzone":
                {
                    float fz = 0f;
                    int last = parts.Length;
                    if (parts.Length > 2 && float.TryParse(parts[parts.Length - 1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var fzz)) { fz = fzz; last--; }
                    CtLog.Info("[Dev] " + AbyssDev.TeleportIntoZone(player, parts.Length > 1 ? string.Join(" ", parts, 1, last - 1) : "Trigger", fz));
                    break;
                }
                case "zones":
                    CtLog.Info("[Dev] zones:" + AbyssDev.Zones(player.transform.position, parts.Length > 1 ? float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 60f));
                    break;
                case "blockers":
                    CtLog.Info("[Dev] blockers: " + BlockerScan.Run());
                    break;
                case "doorclosers":
                    CtLog.Info("[Dev] doorclosers: " + DoorCloserScan.Run());
                    break;
                case "tpentry":
                    CtLog.Info("[Dev] " + AbyssDev.TeleportToEntrance(player, parts.Length > 1 ? parts[1] : "Breakroom", parts.Length > 2 ? float.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture) : 2f));
                    break;
                case "aimat":
                    CtLog.Info("[Dev] " + AbyssDev.AimAt(player, parts.Length > 1 ? string.Join(" ", parts, 1, parts.Length - 1) : "Item"));
                    break;
                case "lookname":
                    CtLog.Info("[Dev] " + AbyssDev.LookAtNamed(player, parts.Length > 1 ? string.Join(" ", parts, 1, parts.Length - 1) : "Skybox"));
                    break;
                case "comps":
                    CtLog.Info("[Dev] comps: " + AbyssDev.Components(parts.Length > 1 ? parts[1] : "DEN_PathSteerer"));
                    break;
                case "lookback":
                    CtLog.Info("[Dev] " + AbyssDev.LookBack(player));
                    break;
                case "fissures":
                    CtLog.Info("[Dev] fissures: " + AbyssDev.Fissures());
                    break;
                case "skyboxes":
                    CtLog.Info("[Dev] skyboxes: " + AbyssDev.Skyboxes());
                    break;
                case "ping":
                    CtLog.Info("[Dev] ping: " + UI.Pings.PingFromCamera());
                    break;
                case "pingat":
                    CtLog.Info("[Dev] pingat: " + UI.Pings.RequestAt(new Vector3(
                        float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture),
                        float.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture),
                        float.Parse(parts[3], System.Globalization.CultureInfo.InvariantCulture))));
                    break;
                case "pingrel":
                {
                    var f = player.transform.forward; f.y = 0f; f.Normalize();
                    var rgt = Vector3.Cross(Vector3.up, f);
                    float pf = float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture);
                    float pu = parts.Length > 2 ? float.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture) : 0f;
                    float pr = parts.Length > 3 ? float.Parse(parts[3], System.Globalization.CultureInfo.InvariantCulture) : 0f;
                    CtLog.Info("[Dev] pingrel: " + UI.Pings.RequestAt(player.transform.position + f * pf + Vector3.up * pu + rgt * pr));
                    break;
                }
                case "pings":
                    CtLog.Info("[Dev] pings: " + UI.Pings.Describe());
                    break;
                case "pitch":
                    player.SetPlayerRotation(new Vector3(float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture), player.transform.eulerAngles.y, 0f));
                    break;
                case "adminrespawn":
                    CtLog.Info("[Dev] adminrespawn: " + Game.Players.AdminMoves.HostMove(Game.Players.AdminMoves.KRespawn,
                        new[] { parts.Length > 1 ? byte.Parse(parts[1]) : (byte)1 }, Game.Players.AdminMoves.DefaultAnchor()));
                    break;
                case "pinggate":
                    CtLog.Info("[Dev] pinggate: " + (UI.Pings.InputAllowed(out var why) ? "allowed" : "blocked: " + why) + " key=" + UI.UiConfig.PingKeyValue);
                    break;
                case "mousebinds":
                case "keybinds":
                {
                    var sb = new StringBuilder();
                    var rp = Rewired.ReInput.isReady ? Rewired.ReInput.players.GetPlayer(0) : null;
                    if (rp == null) { CtLog.Warn("[Dev] binds: Rewired not ready"); break; }
                    var ct = parts[0] == "keybinds" ? Rewired.ControllerType.Keyboard : Rewired.ControllerType.Mouse;
                    foreach (var map in rp.controllers.maps.GetAllMaps(ct))
                    {
                        if (map == null) continue;
                        sb.Append(" [map cat ").Append(map.categoryId).Append(" layout ").Append(map.layoutId).Append(map.enabled ? "" : " off").Append(']');
                        foreach (var aem in map.AllMaps)
                            sb.Append(' ').Append(aem.elementIdentifierName).Append('=').Append(Rewired.ReInput.mapping.GetAction(aem.actionId)?.name ?? ("#" + aem.actionId)).Append(';');
                    }
                    CtLog.Info("[Dev] " + parts[0] + ":" + sb);
                    break;
                }
                case "killas":
                    player.Kill(parts.Length > 1 ? parts[1] : "", null);
                    break;
                default:
                    return false;
            }
            return true;
        }
    }
}
