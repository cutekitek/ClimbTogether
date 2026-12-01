using System.Text;
using ClimbTogether.Game.Players;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Dev
{
    /// <summary>
    /// Dev actions for the world-flow fixes (lift gate, avatars after a host restart), reached from DevModule's
    /// <c>default:</c> branch. Returns null for an action it does not know.
    /// <list type="bullet">
    /// <item><c>liftinfo</c>: every lift's gate state: zone, gate volume, buttons, riders, every player in / out.</item>
    /// <item><c>restartrun</c>: host: <c>CL_GameManager.RestartScene()</c> (what the pause / death screen restart does).</item>
    /// <item><c>avatars</c>: every remote player's puppet state (avatar object, visible, resolved, alive, pose age).</item>
    /// <item><c>tpavatar [m]</c>: stand m metres (default 3) in front of the nearest remote player, looking at them.</item>
    /// <item><c>ifrun N[,M] action</c>: run the action only in those session runs (the -ct-do script replays every run).</item>
    /// <item><c>ifliftat N action</c>: run the action only while the nearest lift is stopped with next path point N.</item>
    /// <item><c>shotrun name</c>: screenshot to ct-logs/name_r&lt;run&gt;.png.</item>
    /// </list>
    /// </summary>
    internal static class WorldFlowDev
    {
        public static string Run(string[] parts, ENT_Player p)
        {
            switch (parts[0])
            {
                case "liftinfo": return Game.Interact.Lifts.DevInfo();
                case "restartrun":
                {
                    var gm = CL_GameManager.gMan;
                    if (gm == null) return "no game manager";
                    if (Net.IsClient) return "clients cannot restart";
                    gm.RestartScene();
                    return "restarting the scene";
                }
                case "avatars": return Avatars();
                case "ifrun":   // ifrun 1,3 <action...>: run the action only in those session runs (the -ct-do script restarts every run)
                {
                    if (parts.Length < 3) return "usage: ifrun N[,M] action";
                    uint run = CurrentRun();
                    foreach (var s in parts[1].Split(','))
                        if (uint.TryParse(s, out var n) && n == run)
                        {
                            DevModule.RunAction(string.Join(" ", parts, 2, parts.Length - 2));
                            return "run " + run + ": ran";
                        }
                    return "run " + run + ": skipped";
                }
                case "ifliftat": // ifliftat N <action...>: run the action only while the nearest lift is stopped with next point N
                {
                    if (parts.Length < 3 || !int.TryParse(parts[1], out var idx)) return "usage: ifliftat N action";
                    var at = p != null ? p.transform.position : Vector3.zero;
                    if (!Game.Interact.Lifts.DevStoppedAt(at, idx)) return "lift not stopped at " + idx + ": skipped";
                    DevModule.RunAction(string.Join(" ", parts, 2, parts.Length - 2));
                    return "lift stopped at " + idx + ": ran";
                }
                case "whenloading": // host: whenloading D <action...>: run the action D s after a peer starts loading the run (RunStart sent, not in game yet)
                {
                    if (parts.Length < 3 || !float.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var delay)) return "usage: whenloading D action";
                    Plugin.Instance.StartCoroutine(WhenLoading(delay, string.Join(" ", parts, 2, parts.Length - 2)));
                    return "armed";
                }
                case "presscounts": // presscounts [nameFrag]: press counts of the replay ledger (InteractReplay) + its counters
                    return Game.Interact.InteractReplay.DevCounts(parts.Length > 1 ? parts[1] : "") + " | zones:" + Game.Interact.Doors.DevFires() + " | " + Game.Interact.InteractReplay.Describe();
                case "shotrun": // shotrun name: screenshot ct-logs/<name>_r<run>.png
                {
                    string dir = System.IO.Path.Combine(BepInEx.Paths.BepInExRootPath, "ct-logs");
                    System.IO.Directory.CreateDirectory(dir);
                    string file = System.IO.Path.Combine(dir, (parts.Length > 1 ? parts[1] : "shot") + "_r" + CurrentRun() + ".png");
                    ScreenCapture.CaptureScreenshot(file);
                    return "screenshot -> " + file;
                }
                case "tpavatar":
                {
                    if (p == null) return "no player";
                    float d = parts.Length > 1 && float.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 3f;
                    foreach (var rp in RemotePlayers.All.Values)
                    {
                        if (!rp.Resolved) continue;
                        var fwd = Quaternion.Euler(0f, rp.Current.Yaw, 0f) * Vector3.forward;
                        var spot = rp.WorldPos + fwd * d + Vector3.up * 0.2f;
                        p.Teleport(spot);
                        var look = rp.WorldPos - spot;
                        p.SetPlayerRotation(new Vector3(0f, Quaternion.LookRotation(new Vector3(look.x, 0f, look.z)).eulerAngles.y, 0f));
                        return $"standing {d} m in front of {rp.Name} at {spot}";
                    }
                    return "no placed remote player";
                }
            }
            return null;
        }

        private static System.Collections.IEnumerator WhenLoading(float delay, string action)
        {
            float until = Time.realtimeSinceStartup + 300f;
            while (Time.realtimeSinceStartup < until)
            {
                foreach (var peer in Net.Peers)
                    if (!peer.IsLocal && !peer.InGame && Game.World.RunLifecycle.Followers.Contains(peer.Id))
                    {
                        CtLog.Info($"[Dev] whenloading: peer {peer.Id} is loading the run; running '{action}' in {delay:0.0} s");
                        yield return new WaitForSecondsRealtime(delay);
                        DevModule.RunAction(action);
                        yield break;
                    }
                yield return null;
            }
            CtLog.Warn("[Dev] whenloading: no peer started loading within 300 s");
        }

        private static uint CurrentRun() =>
            Net.IsHost ? Game.World.RunLifecycle.RunId : Game.World.RunLifecycle.ClientConfig?.RunId ?? 0;

        private static string Avatars()
        {
            var sb = new StringBuilder();
            foreach (var rp in RemotePlayers.All.Values)
            {
                var e = PlayerRegistry.Get(rp.Peer);
                sb.Append($" [#{rp.Peer} {rp.Name} avatar={(rp.Avatar != null ? (rp.Avatar.Root != null ? (rp.Avatar.Visible ? "shown" : "hidden") : "destroyed") : "none")}" +
                          $" proxy={(rp.Proxy != null ? (rp.Proxy.gameObject.activeSelf ? "on" : "off") : "none")} hasState={rp.HasState} resolved={rp.Resolved}" +
                          $" alive={(e != null ? e.Alive.ToString() : "?")} poseDead={rp.PoseDead} poseAge={Net.Time - rp.LastPoseTime:0.0}s buf={rp.Buffer.Count}" +
                          $" lvl={rp.Current.Level} world={rp.WorldPos}]");
            }
            return sb.Length == 0 ? "no remote players" : sb.ToString();
        }
    }
}
