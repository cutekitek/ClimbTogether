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
        private static bool RunTeleport(string action, string[] parts, ENT_Player player)
        {
            switch (parts[0])
            {
                case "tp":
                {
                    ushort lvl = ushort.Parse(parts[1]);
                    if (!LevelSpace.TryGetLevel(lvl, out var t)) { CtLog.Warn($"[Dev] level {lvl} not loaded"); return true; }
                    var m = t.GetComponent<M_Level>();
                    var pos = m != null ? m.GetSpawnPosition() : t.position + Vector3.up * 2f;
                    player.Teleport(pos);
                    CtLog.Info($"[Dev] teleported to level {lvl} at {pos}");
                    break;
                }
                case "tpbreak":
                {
                    ushort cur = PlayerRegistry.Local != null ? PlayerRegistry.Local.Level : (ushort)0;
                    int best = int.MaxValue;
                    foreach (var kv in LevelSpace.Levels)
                    {
                        var ml = kv.Value != null ? kv.Value.GetComponent<M_Level>() : null;
                        if (ml != null && ml.safeArea && kv.Key > cur && kv.Key < best) best = kv.Key;
                    }
                    if (best == int.MaxValue) { CtLog.Warn("[Dev] no breakroom above level " + cur); return true; }
                    LevelSpace.TryGetLevel((ushort)best, out var bt);
                    var pos = Game.Players.Breakrooms.SpawnPoint(bt.GetComponent<M_Level>(), out var anchor);
                    player.Teleport(pos);
                    CtLog.Info($"[Dev] teleported to breakroom level {best} ({bt.name}) at {pos} anchor={(anchor != null ? anchor.name : "none")} active={bt.gameObject.activeInHierarchy}");
                    break;
                }
                case "up":
                    player.Teleport(player.transform.position + Vector3.up * float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture));
                    break;
                case "kill":
                    player.Kill("ct-test", null);
                    break;
                case "shot":
                {
                    string dir = System.IO.Path.Combine(BepInEx.Paths.BepInExRootPath, "ct-logs");
                    System.IO.Directory.CreateDirectory(dir);
                    string file = System.IO.Path.Combine(dir, (parts.Length > 1 ? parts[1] : "shot") + ".png");
                    ScreenCapture.CaptureScreenshot(file);
                    CtLog.Info("[Dev] screenshot -> " + file);
                    break;
                }
                case "look":
                {
                    NetPlayer target = null; float best = float.MaxValue;
                    foreach (var np in PlayerRegistry.All)
                    {
                        if (np.IsLocal) continue;
                        float d = (np.Position - player.transform.position).sqrMagnitude;
                        if (d < best) { best = d; target = np; }
                    }
                    if (target == null) { CtLog.Warn("[Dev] nobody to look at"); return true; }
                    var dir = target.Position - player.transform.position;
                    player.SetPlayerRotation(new Vector3(0f, Quaternion.LookRotation(new Vector3(dir.x, 0f, dir.z)).eulerAngles.y, 0f));
                    CtLog.Info($"[Dev] looking at {target.Name} ({Mathf.Sqrt(best):F1} m)");
                    break;
                }
                case "fwd":
                {
                    var f = player.transform.forward; f.y = 0f; f.Normalize();
                    player.Teleport(player.transform.position + f * float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture));
                    break;
                }
                case "where":
                {
                    var cc = player.GetComponent<CharacterController>();
                    ushort lv = LevelSpace.ToLocal(player.transform.position, out _);
                    bool lvActive = LevelSpace.TryGetLevel(lv, out var lvt) && lvt.gameObject.activeInHierarchy;
                    CtLog.Info($"[Dev] where: pos={player.transform.position} health={player.health:F1} level={lv} levelActive={lvActive} dead={player.dead} cCon={(cc != null && cc.enabled)} grounded={(cc != null && cc.isGrounded)} locked={player.IsLocked()}");
                    break;
                }
                case "tpnear":
                {
                    string want = parts.Length > 1 ? parts[1] : "Turret";
                    AIGameEntity best = null; float bd = float.MaxValue;
                    foreach (var e in UnityEngine.Object.FindObjectsByType<AIGameEntity>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                    {
                        if (e == null || e.dead || e.GetType().Name.IndexOf(want, StringComparison.OrdinalIgnoreCase) < 0) continue;
                        float d = (e.transform.position - player.transform.position).sqrMagnitude;
                        if (d < bd) { bd = d; best = e; }
                    }
                    if (best == null) { CtLog.Warn("[Dev] no entity matching " + want); return true; }
                    var dest = best.transform.position + best.transform.forward * 4f + Vector3.up * 1.5f;
                    player.Teleport(dest);
                    CtLog.Info($"[Dev] teleported near {best.GetType().Name} '{best.name}' at {best.transform.position} (level {LevelSpace.LevelOf(best.transform)})");
                    break;
                }
                case "spawnnear":
                case "spawnat":
                {
                    bool atFeet = parts[0] == "spawnat";
                    string want = parts.Length > 1 ? parts[1] : "Crawler";
                    NetPlayer who = null;
                    if (parts.Length > 2 && byte.TryParse(parts[2], out byte peerId)) who = PlayerRegistry.Get(peerId);
                    if (who == null) foreach (var np in PlayerRegistry.All) if (!np.IsLocal) { who = np; break; }
                    if (who == null) who = PlayerRegistry.Local;
                    GameObject prefab = null; var names = new StringBuilder();
                    foreach (var go in GameAssets.EntityPrefabs())
                    {
                        if (go.GetComponent<GameEntity>() == null) continue;
                        names.Append(go.name).Append(' ');
                        if (prefab == null && go.name.IndexOf(want, StringComparison.OrdinalIgnoreCase) >= 0) prefab = go;
                    }
                    if (prefab == null) { CtLog.Warn($"[Dev] no AI prefab matching {want}; available: {names}"); return true; }
                    var tgt = who.TargetObject != null ? who.TargetObject.transform : player.transform;
                    var fwd = tgt.forward; fwd.y = 0f; if (fwd.sqrMagnitude < 0.01f) fwd = Vector3.forward; fwd.Normalize();
                    var spawnPos = atFeet ? who.Position - Vector3.up * 0.9f : who.Position + fwd * 6f + Vector3.up * 1f;
                    var spawned = UnityEngine.Object.Instantiate(prefab, spawnPos, Quaternion.LookRotation(-fwd));
                    bool routed = SpawnRouting.Announce(spawned);
                    CtLog.Info($"[Dev] spawned {prefab.name} near {who.Name} (peer {who.Peer}) replicated={routed}");
                    break;
                }
                case "sync":
                {
                    double at = double.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture);
                    _atNetTime.Add((at, string.Join(" ", parts, 2, parts.Length - 2)));
                    CtLog.Info($"[Dev] scheduled '{string.Join(" ", parts, 2, parts.Length - 2)}' at net time {at} (now {Net.Time:F1})");
                    break;
                }
                default:
                    return false;
            }
            return true;
        }
    }
}
