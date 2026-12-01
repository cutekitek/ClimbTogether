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
                case "pausestate":  // shared pause: mask, menu, timeScale, audio, heal counters
                    return Game.World.SessionPause.Describe() + $" isPaused={(CL_GameManager.gMan != null && CL_GameManager.gMan.isPaused)} runHasEnded={CL_GameManager.runHasEnded}";
                case "pausemute":   // host: pausemute S: send no pause state for S s (simulates lost pause / unpause messages)
                    Game.World.SessionPause.DevMuteUntil = Time.unscaledTime + (parts.Length > 1 && float.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var mute) ? mute : 15f);
                    return "pause state muted until t+" + (Game.World.SessionPause.DevMuteUntil - Time.unscaledTime).ToString("0");
                case "pausemenu":   // the pause menu's buttons: label, active, onClick wiring
                    return PauseMenuDump();
                case "pausebutton": // pausebutton <label fragment>: click that pause-menu button (its real onClick wiring)
                    return PauseMenuClick(parts.Length > 1 ? string.Join(" ", parts, 1, parts.Length - 1) : "");
                case "hidepausemenu": // hide the pause menu GameObject without UnPause (a path the mod does not see)
                {
                    var gm = CL_GameManager.gMan;
                    if (gm == null || gm.pauseMenu == null) return "no pause menu";
                    gm.pauseMenu.SetActive(false);
                    return "pause menu hidden";
                }
                case "feet":        // the local body: pivot, capsule bottom, floor under it, gap
                {
                    if (p == null) return "no player";
                    float off = Game.Players.SpawnPlacement.FeetOffset(p);
                    var pos = p.transform.position;
                    string floor = Physics.Raycast(pos, Vector3.down, out var hit, 50f, Game.Players.SpawnPlacement.WorldMask(p), QueryTriggerInteraction.Ignore)
                        ? $"floor y {hit.point.y:0.00} ({hit.collider.name}) gap {(pos.y - off - hit.point.y):0.00} m" : "no floor within 50 m";
                    return $"pivot {pos} feetOffset {off:0.00} (height {p.cCon.height:0.00} center {p.cCon.center} radius {p.cCon.radius:0.00} scale {p.transform.lossyScale.y:0.00}) bottom y {pos.y - off:0.00} {floor} grounded={p.cCon.isGrounded} dead={p.dead} vel={p.GetVelocity()}";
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

        private static string Label(Component c)
        {
            var tmp = c.GetComponentInChildren<TMPro.TMP_Text>(true);
            if (tmp != null) return tmp.text;
            var t = c.GetComponentInChildren<UnityEngine.UI.Text>(true);
            return t != null ? t.text : c.name;
        }

        private static string PauseMenuDump()
        {
            var gm = CL_GameManager.gMan;
            if (gm == null || gm.pauseMenu == null) return "no pause menu";
            var sb = new StringBuilder($"pauseMenu '{gm.pauseMenu.name}' active={gm.pauseMenu.activeInHierarchy}");
            foreach (var b in gm.pauseMenu.GetComponentsInChildren<UnityEngine.UI.Button>(true))
            {
                sb.Append($"\n  [{Label(b).Trim()}] '{b.name}' active={b.gameObject.activeInHierarchy}");
                var ev = b.onClick;
                for (int i = 0; i < ev.GetPersistentEventCount(); i++)
                    sb.Append($" -> {(ev.GetPersistentTarget(i) != null ? ev.GetPersistentTarget(i).GetType().Name + "@" + ev.GetPersistentTarget(i).name : "null")}.{ev.GetPersistentMethodName(i)}");
            }
            return sb.ToString();
        }

        private static string PauseMenuClick(string frag)
        {
            var gm = CL_GameManager.gMan;
            if (gm == null || gm.pauseMenu == null) return "no pause menu";
            foreach (var b in gm.pauseMenu.GetComponentsInChildren<UnityEngine.UI.Button>(false))
            {
                string label = Label(b).Trim();
                if (frag.StartsWith("="))   // "=Exit": the label exactly (the confirmation screens' buttons)
                {
                    if (!string.Equals(label, frag.Substring(1), System.StringComparison.OrdinalIgnoreCase)) continue;
                }
                else if (frag.Length > 0 && label.IndexOf(frag, System.StringComparison.OrdinalIgnoreCase) < 0 && b.name.IndexOf(frag, System.StringComparison.OrdinalIgnoreCase) < 0) continue;
                b.onClick.Invoke();
                return $"clicked [{label}] '{b.name}'";
            }
            return $"no active pause-menu button matching '{frag}'";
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
