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
        private static bool RunHands(string action, string[] parts, ENT_Player player)
        {
            switch (parts[0])
            {
                case "swaphands":
                {
                    AccessTools.Method(typeof(Inventory), "SwapHands")?.Invoke(Inventory.instance, null);
                    var h = Inventory.instance.itemHands;
                    CtLog.Info($"[Dev] swaphands -> L={h[0].currentItem?.prefabName ?? "-"} R={h[1].currentItem?.prefabName ?? "-"} | {Game.Interact.Items.Describe()}");
                    break;
                }
                case "held":
                {
                    var sb = new StringBuilder();
                    foreach (var rp in Game.Players.RemotePlayers.All.Values)
                    {
                        sb.Append(rp.Name).Append(": ");
                        for (int i = 0; i < rp.Held.Length; i++)
                            sb.Append(i).Append('=').Append(string.IsNullOrEmpty(rp.Held[i].Prefab) ? "-" : rp.Held[i].Prefab)
                              .Append(rp.Held[i].LampOn ? $"(lamp {rp.Held[i].Intensity:F2})" : "").Append(' ');
                        sb.Append(rp.Avatar != null && rp.Avatar.Visible ? "[visible] " : "[hidden] ");
                    }
                    CtLog.Info("[Dev] held: " + (sb.Length == 0 ? "no remote players" : sb.ToString()));
                    break;
                }
                case "handsinfo":
                    CtLog.Info("[Dev] handsinfo: " + HandSpritesDev.DumpLocalRig(parts.Length > 1 ? parts[1] : ""));
                    break;
                case "hands":
                    CtLog.Info("[Dev] hands: " + (parts.Length > 1 && parts[1] == "dump"
                        ? HandSpritesDev.DumpRemote(parts.Length > 2 ? parts[2] : "")
                        : Game.Players.RemoteHands.Describe()));
                    break;
                case "useitem":
                    CtLog.Info("[Dev] useitem: " + HandSpritesDev.UseItem(parts.Length > 1 ? int.Parse(parts[1]) : 0,
                        parts.Length > 2 ? float.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture) : 0.1f));
                    break;
                case "grabhold":
                    CtLog.Info("[Dev] grabhold: " + HandSpritesDev.GrabHold(parts.Length > 1 && parts[1] != "both" ? int.Parse(parts[1]) : -1));
                    break;
                case "tphold":
                    CtLog.Info("[Dev] tphold: " + HandSpritesDev.TpHold(
                        parts.Length > 1 ? float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 25f,
                        parts.Length > 2 ? float.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture) : 1.5f));
                    break;
                case "tpbehind":
                    CtLog.Info("[Dev] tpbehind: " + HandSpritesDev.TpBehind(
                        parts.Length > 1 ? float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 2.5f,
                        parts.Length > 2 ? float.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture) : 0f));
                    break;
                case "handskinsend":
                    Game.Players.HandLook.DebugSkinOverride = parts.Length > 1 && parts[1] != "off" ? parts[1] : null;
                    CtLog.Info("[Dev] handskinsend: " + (Game.Players.HandLook.DebugSkinOverride ?? "off"));
                    break;
                case "handscan":
                    CtLog.Info("[Dev] handscan: " + HandScan.ScanAll(parts.Length > 1 ? float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 1.3f));
                    break;
                case "handforce":
                    CtLog.Info("[Dev] handforce: " + HandSpritesDev.ForceItem(parts.Length > 1 ? parts[1] : "off", parts.Length > 2 ? int.Parse(parts[2]) : 1));
                    break;
                case "handlegacy":
                    Game.Players.HandRigs.LegacySizing = parts.Length > 1 && parts[1] == "on";
                    CtLog.Info("[Dev] handlegacy: " + Game.Players.HandRigs.LegacySizing);
                    break;
                case "triggerkill":
                    CtLog.Info("[Dev] triggerkill: " + TriggerKiller.Spawn());
                    break;
                case "leave":
                    CtLog.Info("[Dev] leave: leaving the session");
                    SessionControl.Leave();
                    break;
                case "handdefer":
                    Game.Players.RemoteHand.DeferStatic = !(parts.Length > 1 && parts[1] == "off");
                    CtLog.Info("[Dev] handdefer: " + Game.Players.RemoteHand.DeferStatic);
                    break;
                case "handcycle":
                    CtLog.Info("[Dev] handcycle: " + HandSpritesDev.CycleItems(
                        parts.Length > 1 ? float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 0.25f, parts.Length > 2 ? int.Parse(parts[2]) : 1));
                    break;
                case "lookhands":
                    CtLog.Info("[Dev] lookhands: " + HandSpritesDev.LookAtRemote(parts.Length > 1 && parts[1] == "head"));
                    break;
                case "handskins":
                    CtLog.Info("[Dev] handskins: " + HandSpritesDev.ListSkins());
                    break;
                case "handskin":
                    CtLog.Info("[Dev] handskin: " + HandSpritesDev.SetLocalSkin(parts.Length > 1 ? parts[1] : "none",
                        parts.Length > 2 ? int.Parse(parts[2]) : -1, parts.Length > 3 ? int.Parse(parts[3]) : -1));
                    break;
                default:
                    return false;
            }
            return true;
        }
    }
}
