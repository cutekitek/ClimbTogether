using System.Collections;
using System.Globalization;
using System.Text;
using ClimbTogether.Game.Players;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Dev
{
    /// <summary>
    /// Dev actions of player grabbing (-ct-do). Returns null for an action it does not know.
    /// <list type="bullet">
    /// <item><c>grabinfo</c>: layers, link table, load, local position / velocity / grip, grab bodies.</item>
    /// <item><c>tpgrab [0|1|both] [below] [back]</c>: stand behind / below the nearest remote player and grab their body.</item>
    /// <item><c>grabplayer [0|1|both] [force]</c>: grab the nearest remote body within reach ("force" skips the local loop check).</item>
    /// <item><c>catch [height]</c>: teleport height m (default 3) above the nearest remote player and grab them when falling past.</item>
    /// <item><c>grabdrop</c> (hands on players let go), <c>letgo</c> (every hand), <c>jump</c> (a jump now).</item>
    /// <item><c>movefor X Y Z S</c>: move the local player by (X,Y,Z) m/s for S s (a stand-in for climbing / a lift).</item>
    /// <item><c>climbfor S [camY]</c>: hold the climb input for S s, looking up (camY, default -45).</item>
    /// <item><c>tpwall [maxDist] [0|1|both]</c>: hang with both hands (or one) from the nearest free level handhold (no floor below).</item>
    /// <item><c>grabtoggle on|off</c>: the PlayerGrabbing config (live; the host's value is the session's).</item>
    /// <item><c>grablog S [interval]</c>: log position, velocity, grip and load every interval (0.25 s) for S s.</item>
    /// </list>
    /// </summary>
    internal static class PlayerGrabDev
    {
        private static float F(string[] parts, int i, float def) =>
            parts.Length > i && float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : def;

        public static string Run(string[] parts, ENT_Player p)
        {
            switch (parts[0])
            {
                case "grabinfo": return Info(p);
                case "tpgrab": return TpGrab(p, Which(parts, 1), F(parts, 2, 0.9f), F(parts, 3, 0.45f));
                case "grabplayer": return Grab(p, Which(parts, 1), System.Array.IndexOf(parts, "force") > 0);
                case "catch":
                    Plugin.Instance.StartCoroutine(Catch(p, F(parts, 1, 3f)));
                    return "catch armed";
                case "grabdrop":
                {
                    int n = 0;
                    for (int i = 0; i < 2; i++) if (PlayerGrab.HeldPeer(p.hands[i]) != NetConst.InvalidPeer) { p.hands[i].DropHand(); n++; }
                    return $"dropped {n} hand(s) holding players";
                }
                case "letgo":
                    p.DropHang(0.3f);
                    return "let go of everything at " + State(p);
                case "jump":
                    p.ForceJump();
                    return "jump at " + State(p);
                case "movefor":
                    PlayerGrabPatches.DevMove = new Vector3(F(parts, 1, 0f), F(parts, 2, 2f), F(parts, 3, 0f));
                    PlayerGrabPatches.DevMoveUntil = Time.time + F(parts, 4, 2f);
                    return $"moving {PlayerGrabPatches.DevMove} m/s until t+{F(parts, 4, 2f):0.0}";
                case "tpwall": return TpWall(p, F(parts, 1, 150f), Which(parts, 2));
                case "grabtoggle":
                    if (GrabConfig.Enabled != null) GrabConfig.Enabled.Value = !(parts.Length > 1 && parts[1] == "off");
                    return "PlayerGrabbing = " + GrabConfig.Local;
                case "climbfor":
                    PlayerGrabPatches.DevClimbUntil = Time.time + F(parts, 1, 2f);
                    GameAccess.SetCamY(p, F(parts, 2, -45f));
                    return $"holding the climb input for {F(parts, 1, 2f):0.0} s at {State(p)}";
                case "grablog":
                    Plugin.Instance.StartCoroutine(Log(F(parts, 1, 5f), F(parts, 2, 0.25f)));
                    return "logging";
            }
            return ReachDev.Run(parts, p);
        }

        private static int Which(string[] parts, int i) => parts.Length > i && parts[i] == "0" ? 0 : parts.Length > i && parts[i] == "1" ? 1 : -1;

        private static PlayerGrabBody Nearest(ENT_Player p)
        {
            PlayerGrabBody best = null; float bd = float.MaxValue;
            foreach (var b in PlayerGrab.Bodies.Values)
            {
                if (b == null || !b.gameObject.activeInHierarchy) continue;
                float d = (b.transform.position - p.transform.position).sqrMagnitude;
                if (d < bd) { bd = d; best = b; }
            }
            return best;
        }

        internal static string State(ENT_Player p)
        {
            if (p == null) return "no player";
            var v = PlayerGrabPatches.Vel(p);
            float g0 = p.hands[0].gripStrength, g1 = p.hands[1].gripStrength;
            return $"pos={F3(p.transform.position)} vel={F3(v * PlayerGrab.VelScale)}m/s grip={g0:0.00}/{g1:0.00} hang={p.IsHanging()} ground={p.IsGrounded(false)} me={PlayerGrab.LocalLinks} load={PlayerGrab.LocalLoad:0.00}";
        }

        private static string F3(Vector3 v) => $"({v.x:0.00},{v.y:0.00},{v.z:0.00})";

        private static string Info(ENT_Player p)
        {
            var sb = new StringBuilder();
            sb.Append(State(p)).Append(" | ").Append(PlayerGrab.Describe()).Append(" | queriesHitTriggers=").Append(Physics.queriesHitTriggers);
            if (p != null)
            {
                sb.Append(" | interactMask=");
                for (int i = 0; i < 32; i++) if ((p.interactMask.value & (1 << i)) != 0) sb.Append(LayerMask.LayerToName(i)).Append(',');
            }
            foreach (var b in PlayerGrab.Bodies.Values)
            {
                if (b == null) continue;
                sb.Append($" | body#{b.Peer} {(b.gameObject.activeInHierarchy ? "on" : "off")} trigger={b.Col.isTrigger} layer={LayerMask.LayerToName(b.gameObject.layer)} pos={F3(b.transform.position)} frame={F3(b.FrameVel)} inUse={b.Hold?.GetInUse()}");
                if (p != null)
                {
                    var c = p.cam.transform;
                    bool hit = Physics.Raycast(c.position, (b.transform.position - c.position).normalized, out var h, 30f, p.interactMask);
                    sb.Append($" ray->{(hit ? h.collider.name : "none")}");
                }
            }
            return sb.ToString();
        }

        private static string Grab(ENT_Player p, int which, bool force)
        {
            var b = Nearest(p);
            if (b == null) return "no grab body";
            if (!force && !PlayerGrab.CanGrab(b.Peer, out string why)) return $"refused locally: {why}";
            if (b.Hold != null && !force)
            {
                // the vanilla gate (CL_Handhold.CanInteract -> modules) as the real grab input would see it
                foreach (var m in b.Hold.modules) if (!m.CanInteract(p, p.hands[0])) return "refused by the handhold rule";
            }
            var cam = p.cam.transform;
            Vector3 pt = b.Col.ClosestPoint(cam.position);
            float dist = (pt - cam.position).magnitude;
            if (dist > p.GetInteractDistance(0) * 1.2f) return $"body #{b.Peer} out of reach ({dist:0.00} m)";
            var right = cam.right;
            int n = 0;
            for (int i = 0; i < 2; i++)
            {
                if (which >= 0 && which != i) continue;
                var h = p.hands[i];
                if (h.GetHandItem() != null) continue;
                var info = Clickable.InteractionInfo.CreateNewInfo(p, h, "dev");
                Vector3 hp = b.Col.ClosestPoint(cam.position + right * (which < 0 ? (i == 0 ? -0.15f : 0.15f) : 0f));
                info.interactionPoint = hp;
                h.GrabHold(b.transform, hp, info);
                n++;
            }
            return $"grabbed peer {b.Peer} with {n} hand(s) at {dist:0.00} m; {State(p)}";
        }

        private static string TpGrab(ENT_Player p, int which, float below, float back)
        {
            var b = Nearest(p);
            if (b == null) return "no grab body";
            RemotePlayers.All.TryGetValue(b.Peer, out var rp);
            var fwd = rp?.Avatar != null ? rp.Avatar.Forward : Vector3.forward;
            fwd.y = 0f; fwd = fwd.sqrMagnitude > 1e-4f ? fwd.normalized : Vector3.forward;
            var pos = b.transform.position - fwd * back - Vector3.up * below;
            p.Teleport(pos);
            p.SetPlayerRotation(new Vector3(0f, Quaternion.LookRotation(fwd).eulerAngles.y, 0f));
            var cam = p.cam.transform;
            float pitch = -Mathf.Asin(Mathf.Clamp((b.transform.position - cam.position).normalized.y, -1f, 1f)) * Mathf.Rad2Deg;
            GameAccess.SetCamY(p, pitch);
            return "teleported below #" + b.Peer + ": " + Grab(p, which, false);
        }

        /// <summary>
        /// Hang with both hands on the nearest vertical climbable surface (any level handhold collider, ropes and grab
        /// bodies excluded) within <paramref name="maxDist"/> m that has room for a player in front of it.
        /// </summary>
        private static string TpWall(ENT_Player p, float maxDist, int which = -1)
        {
            var origin = p.transform.position;
            var cands = new System.Collections.Generic.List<(float d, Collider c, CL_Handhold h)>();
            int total = 0;
            foreach (var hh in Object.FindObjectsByType<CL_Handhold>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (hh == null || hh is CL_Handhold_Rope || hh.GetComponent<PlayerGrabBody>() != null || !hh.active) continue;
                if (hh.name.IndexOf("Fake", System.StringComparison.OrdinalIgnoreCase) >= 0) continue;
                total++;
                var col = hh.GetComponent<Collider>();
                if (col == null || col.isTrigger || !col.enabled) continue;
                var b = col.bounds;
                if (b.size.magnitude > 12f) continue;   // a grip or ledge, not a whole climbable building
                float d = (b.ClosestPoint(origin) - origin).magnitude;
                if (d <= maxDist) cands.Add((d, col, hh));
            }
            cands.Sort((a, c) => a.d.CompareTo(c.d));
            int tried = 0;
            foreach (var (d, col, hh) in cands)
            {
                if (++tried > 80) break;
                var b = col.bounds;
                Vector3 top = col.ClosestPoint(b.center + Vector3.up * (b.extents.y + 1f));
                for (int k = 0; k < 8; k++)
                {
                    var dir = Quaternion.Euler(0f, k * 45f, 0f) * Vector3.forward;
                    var body = top + dir * 0.6f + Vector3.down * 1.1f;
                    // room for this player hanging there and for a second one below it, and no floor within 2.5 m
                    if (Blocked(body - Vector3.up * 0.6f, body + Vector3.up * 0.6f, col)) continue;
                    if (Blocked(body + dir * 0.3f - Vector3.up * 2.2f, body + dir * 0.3f - Vector3.up * 0.9f, col)) continue;
                    if (Physics.Raycast(body, Vector3.down, 3.5f, ~0, QueryTriggerInteraction.Ignore)) continue;
                    p.Teleport(body);
                    p.SetPlayerRotation(new Vector3(0f, Quaternion.LookRotation(-dir).eulerAngles.y, 0f));
                    GameAccess.SetCamY(p, -35f);
                    var side = Vector3.Cross(Vector3.up, -dir);
                    for (int i = 0; i < 2; i++)
                    {
                        var h = p.hands[i];
                        if (h.GetHandItem() != null || (which >= 0 && which != i)) continue;
                        Vector3 pt = col.ClosestPoint(top + side * (i == 0 ? -0.15f : 0.15f));
                        var info = Clickable.InteractionInfo.CreateNewInfo(p, h, "dev");
                        info.interactionPoint = pt;
                        h.GrabHold(hh.transform, pt, info);
                    }
                    return $"hanging from '{hh.name}' ({d:0} m away, {total} handholds, {cands.Count} candidates) at {F3(top)}; {State(p)}";
                }
            }
            return $"no free vertical climbable surface within {maxDist} m ({total} handholds, {cands.Count} walls)";
        }

        private static readonly Collider[] _overlap = new Collider[16];

        private static bool Blocked(Vector3 a, Vector3 b, Collider ignore)
        {
            int n = Physics.OverlapCapsuleNonAlloc(a, b, 0.32f, _overlap, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                var c = _overlap[i];
                if (c == null || c == ignore || c.GetComponentInParent<ENT_Player>() != null || c.GetComponent<PlayerGrabBody>() != null || c.GetComponent<RemotePlayerProxy>() != null) continue;
                return true;
            }
            return false;
        }

        private static IEnumerator Catch(ENT_Player p, float height)
        {
            var b = Nearest(p);
            if (b == null) { CtLog.Info("[Dev] catch: no grab body"); yield break; }
            p.Teleport(b.transform.position + Vector3.up * height + (p.transform.position - b.transform.position).normalized * 0.1f);
            CtLog.Info($"[Dev] catch: dropped from {height:0.0} m above #{b.Peer}: {State(p)}");
            float until = Time.time + 4f;
            while (Time.time < until && p != null && b != null)
            {
                yield return new WaitForFixedUpdate();
                var cam = p.cam.transform;
                Vector3 pt = b.Col.ClosestPoint(cam.position);
                float d = (pt - cam.position).magnitude;
                if (d < 1.4f && PlayerGrabPatches.Vel(p).y < 0f)
                {
                    CtLog.Info($"[Dev] catch: falling past at {d:0.00} m, vel {PlayerGrabPatches.Vel(p).y * PlayerGrab.VelScale:0.00} m/s");
                    GameAccess.SetCamY(p, 60f);
                    CtLog.Info("[Dev] catch: " + Grab(p, -1, false));
                    yield break;
                }
            }
            CtLog.Info("[Dev] catch: never came within reach: " + State(p));
        }

        private static IEnumerator Log(float seconds, float interval)
        {
            float until = Time.time + seconds;
            while (Time.time < until)
            {
                var p = ENT_Player.playerObject;
                if (p != null)
                    CtLog.Info($"[GrabLog] t={Net.Time:0.00} {State(p)} pending={PlayerGrab.PendingImpulse.y:0.0000} support={PlayerGrab.LastSupport.y:0.0000} frame={PlayerGrab.LastFrame.y * PlayerGrab.VelScale:0.00} applied={PlayerGrab.ImpulsesApplied} lastY={PlayerGrab.LastAppliedY:0.0000} maxImp={PlayerGrab.WindowMax * PlayerGrab.VelScale:0.00}m/s");
                PlayerGrab.WindowMax = 0f;
                yield return new WaitForSeconds(interval);
            }
        }
    }
}
