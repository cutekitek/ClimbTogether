using System.Collections;
using System.Globalization;
using System.Text;
using ClimbTogether.Game.Entities;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Dev
{
    /// <summary>
    /// Dev actions of the endless-mass pass (-ct-do, reached from DevModule's default branch). Returns null for an
    /// action it does not know.
    /// <list type="bullet">
    /// <item><c>masslog S [dt]</c>: every dt s (default 3) for S s, one line with the gamemode, the mass (world y,
    ///   offset-free y, flags, speed, multipliers), its target, the travel distances and every player's height.</item>
    /// <item><c>climbsteps M N [dt]</c>: N teleports of M metres up, dt s apart (default 2): a climb the mass must follow.</item>
    /// <item><c>massinfo</c>: one masslog line now.</item>
    /// <item><c>masslevels</c>: loaded levels (id, name, spawn height, safe area, massSpeedMult).</item>
    /// <item><c>hoplevels K N [dt]</c>: N teleports, dt s apart (default 6), each to the spawn point of the level K
    ///   ids above the one the local player stands in: a climb through the generated levels.</item>
    /// </list>
    /// </summary>
    internal static class MassDev
    {
        private static readonly CultureInfo Ci = CultureInfo.InvariantCulture;

        public static string Run(string[] parts, ENT_Player p)
        {
            switch (parts[0])
            {
                case "masslog":
                {
                    float s = parts.Length > 1 ? float.Parse(parts[1], Ci) : 60f;
                    float dt = parts.Length > 2 ? float.Parse(parts[2], Ci) : 3f;
                    Plugin.Instance.StartCoroutine(Log(s, Mathf.Max(0.2f, dt)));
                    return $"logging the mass every {dt:0.#} s for {s:0} s";
                }
                case "massinfo": return Line();
                case "masslevels":
                {
                    var sb = new StringBuilder();
                    foreach (var kv in LevelSpace.Levels)
                    {
                        var ml = kv.Value != null ? kv.Value.GetComponent<M_Level>() : null;
                        if (ml == null) continue;
                        sb.Append($" [{kv.Key} {ml.name} spawnY {ml.GetSpawnPosition().y:0.0} safe {ml.safeArea} mult {ml.massSpeedMult:0.##} active {kv.Value.gameObject.activeInHierarchy}]");
                    }
                    return sb.ToString();
                }
                case "hoplevels":
                {
                    int k = parts.Length > 1 ? int.Parse(parts[1], Ci) : 1;
                    int n = parts.Length > 2 ? int.Parse(parts[2], Ci) : 3;
                    float dt = parts.Length > 3 ? float.Parse(parts[3], Ci) : 6f;
                    Plugin.Instance.StartCoroutine(Hop(k, n, dt));
                    return $"hopping {n} x {k} level(s), every {dt:0.#} s";
                }
                case "climbsteps":
                {
                    if (p == null) return "no local player";
                    float m = parts.Length > 1 ? float.Parse(parts[1], Ci) : 5f;
                    int n = parts.Length > 2 ? int.Parse(parts[2], Ci) : 10;
                    float dt = parts.Length > 3 ? float.Parse(parts[3], Ci) : 2f;
                    Plugin.Instance.StartCoroutine(Climb(m, n, dt));
                    return $"climbing {n} x {m:0.#} m, every {dt:0.#} s";
                }
            }
            return null;
        }

        private static IEnumerator Log(float seconds, float dt)
        {
            float end = Time.realtimeSinceStartup + seconds;
            while (Time.realtimeSinceStartup < end)
            {
                CtLog.Info("[MassDev] " + Line());
                float next = Time.realtimeSinceStartup + dt;
                while (Time.realtimeSinceStartup < next) yield return null;
            }
        }

        private static IEnumerator Climb(float m, int n, float dt)
        {
            for (int i = 0; i < n; i++)
            {
                var p = ENT_Player.GetPlayer();
                if (p == null || p.dead) yield break;
                p.Teleport(p.transform.position + Vector3.up * m);
                float next = Time.realtimeSinceStartup + dt;
                while (Time.realtimeSinceStartup < next) yield return null;
            }
            var q = ENT_Player.GetPlayer();
            CtLog.Info($"[MassDev] climb done at y {(q != null ? q.transform.position.y : float.NaN):0.0}");
        }

        private static IEnumerator Hop(int k, int n, float dt)
        {
            for (int i = 0; i < n; i++)
            {
                var p = ENT_Player.GetPlayer();
                if (p == null || p.dead) yield break;
                ushort cur = LevelSpace.Locate(p.transform.position);
                if (PlayerRegistry.Local != null && PlayerRegistry.Local.Level != LevelSpace.NoLevel) cur = PlayerRegistry.Local.Level;
                ushort target = (ushort)(cur + k);
                if (LevelSpace.TryGetLevel(target, out var t) && t.GetComponent<M_Level>() is M_Level ml)
                {
                    var pos = ml.GetSpawnPosition();
                    p.Teleport(pos);
                    CtLog.Info($"[MassDev] hop {i + 1}/{n}: level {cur} -> {target} ({ml.name}) at y {pos.y:0.0}");
                }
                else CtLog.Info($"[MassDev] hop {i + 1}/{n}: level {target} not loaded (in {cur})");
                float next = Time.realtimeSinceStartup + dt;
                while (Time.realtimeSinceStartup < next) yield return null;
            }
        }

        internal static string Line()
        {
            var sb = new StringBuilder();
            sb.Append(Net.IsHost ? "host" : Net.IsClient ? "client" : "solo");
            var gm = CL_GameManager.gamemode;
            sb.Append(" gm ").Append(gm != null ? gm.name : "-");
            try { sb.Append(" endless ").Append(CL_GameManager.GetBaseGamemode()?.HasTag("endless") ?? false); } catch { sb.Append(" endless ?"); }
            var f = DEN_DeathFloor.instance;
            if (f == null) sb.Append(" | no mass");
            else
            {
                float y = f.transform.position.y;
                sb.Append($" | mass y {y:0.0} free {y - LevelSpace.WorldOffset().y:0.0} inHier {f.gameObject.activeInHierarchy} active {MassNet.Active(f)} canKill {MassNet.CanKill(f)}")
                  .Append($" started {MassNet.HasStarted(f)} speed {f.speed:0.###} max {f.maxSpeed:0.##} speedMult {MassNet.SpeedMult(f):0.##} frame {f.GetCurrentSpeedMult():0.##}")
                  .Append($" rubber {MassNet.Rubberband(f)} recenter {MassGate.Recentering(f)} object {MassGate.ObjectActive}");
                if (Net.IsClient && MassNet.Instance != null) sb.Append($" rep {MassNet.Instance.HasState}/{MassNet.Instance.RepY:0.0}");
            }
            var chased = MassControl.ChasedPlayer;
            sb.Append(" | chases ").Append(chased != null ? chased.ToString() : "-").Append(' ').Append(MassAbyss.Describe());
            sb.Append(" | ").Append(MassRun.Describe());
            try
            {
                sb.Append($" | travel {CL_GameManager.GetPlayerTravelDistance():0.0}");
                if (Net.IsHost) sb.Append($" team {MassControl.TravelDistance():0.0} reports {MassControl.ReportCount}");
                sb.Append($" allowScores {CL_GameManager.gMan != null && CL_GameManager.gMan.allowScores}");
            }
            catch { }
            sb.Append(" | players");
            foreach (var p in PlayerRegistry.All) sb.Append($" {p.Peer}:{(p.Alive ? "A" : "D")}@{p.Position.y:0.0}");
            return sb.ToString();
        }
    }
}
