using System.IO;
using UnityEngine;

namespace ClimbTogether.Dev
{
    internal static class RideDev
    {
        public static string Run(string[] parts, ENT_Player p)
        {
            switch (parts[0])
            {
                case "findtexts":
                {
                    if (parts.Length < 2) return "usage: findtexts A,B,C";
                    var sb = new System.Text.StringBuilder();
                    foreach (var frag in parts[1].Split(','))
                    {
                        if (string.IsNullOrEmpty(frag)) continue;
                        string res = LevelProbe.FindText(frag);
                        string src = LevelProbe.OutFile("findtext.txt");
                        File.Copy(src, LevelProbe.OutFile("findtext-" + frag + ".txt"), true);
                        sb.Append($" {frag}: {res};");
                    }
                    return sb.ToString();
                }
                case "leveldumps":
                {
                    if (parts.Length < 2) return "usage: leveldumps A,B,C";
                    var sb = new System.Text.StringBuilder();
                    foreach (var frag in parts[1].Split(','))
                        if (!string.IsNullOrEmpty(frag)) sb.Append(' ').Append(LevelProbe.Dump(frag, parts.Length > 2 ? parts[2] : "")).Append(';');
                    return sb.ToString();
                }
                case "ridescan":
                    return Game.Interact.Rides.Scan(LevelProbe.LevelPrefabs(), LevelProbe.OutFile("ridescan.txt"));
                case "rides":
                    return Game.Interact.Rides.Describe();
                case "rideinfo":
                    return Game.Interact.Rides.DevInfo();
                case "tpride":
                    if (p == null) return "no player";
                    return Game.Interact.Rides.DevGo(p, parts.Length > 1 ? float.Parse(parts[1], Ci) : 0f, parts.Length > 2 ? float.Parse(parts[2], Ci) : 0f);
                case "bounds":
                {
                    if (parts.Length < 2) return "usage: bounds NameFrag";
                    var sb = new System.Text.StringBuilder();
                    int n = 0;
                    foreach (var t in Object.FindObjectsByType<Transform>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                    {
                        if (t == null || t.name.IndexOf(parts[1], System.StringComparison.OrdinalIgnoreCase) < 0 || ++n > 20) continue;
                        var c = t.GetComponent<Collider>(); var rr = t.GetComponent<Renderer>();
                        sb.Append($"\n  {t.name} pos {t.position} rot {t.eulerAngles} collider {(c != null ? c.bounds.ToString() : "-")} renderer {(rr != null ? rr.bounds.ToString() : "-")} layer {LayerMask.LayerToName(t.gameObject.layer)}");
                    }
                    return n + " objects" + sb;
                }
                case "tpzoneride":
                    if (p == null) return "no player";
                    return Game.Interact.ZoneRides.DevGo(p, parts.Length > 1 ? float.Parse(parts[1], Ci) : 0f);
                case "ridestart":
                    if (p == null) return "no player";
                    return Game.Interact.Rides.DevStart(p);
                case "ridelog":
                {
                    float s = parts.Length > 1 ? float.Parse(parts[1], Ci) : 30f;
                    float dt = parts.Length > 2 ? float.Parse(parts[2], Ci) : 1f;
                    Plugin.Instance.StartCoroutine(Log(s, Mathf.Max(0.2f, dt)));
                    return $"logging rides every {dt:0.#} s for {s:0} s";
                }
            }
            return null;
        }

        private static readonly System.Globalization.CultureInfo Ci = System.Globalization.CultureInfo.InvariantCulture;

        private static System.Collections.IEnumerator Log(float seconds, float dt)
        {
            float end = Time.realtimeSinceStartup + seconds;
            while (Time.realtimeSinceStartup < end)
            {
                var lp = ENT_Player.GetPlayer();
                CtLog.Info($"[Dev] ridelog net {ClimbTogether.Networking.Net.Time:0.0} player {(lp != null ? lp.transform.position.ToString() : "-")} | {Game.Interact.Rides.Describe()}");
                yield return new WaitForSecondsRealtime(dt);
            }
        }
    }
}
