using System.Collections;
using System.Globalization;
using System.Text;
using ClimbTogether.Game.Players;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Dev
{
    /// <summary>
    /// Dev actions of the reach rule of player grabbing (reached through <see cref="PlayerGrabDev.Run"/>).
    /// <list type="bullet">
    /// <item><c>reach [0|1|both|off] [S] [away]</c>: hold the grab input of that hand (default both) for S s (default 8),
    /// like a player holding the mouse button: the game's own input is pressed (vanilla open-hand pose, grab memory).
    /// <c>down</c> first looks down past the feet, <c>away</c> turns around and looks up, so the held button does not
    /// grab the wall in front. <c>virtual</c>: only the reach rule sees the held input (the game does not: no vanilla
    /// grab memory), a stand-in for a hanging supporter who keeps the cursor off walls.</item>
    /// <item><c>reachinfo</c>: the local hands (free, input, state, item) and the reach table.</item>
    /// <item><c>grabat [legs|body|head] [0|1] [S]</c>: the real grab: aim at that part of the nearest remote body and hold
    /// that hand's grab input for S s (default 2); the vanilla interact cast, the handhold rule and grab memory decide.
    /// Logs where the hold point landed on the body.</item>
    /// <item><c>tpgrabat [legs|body|head] [0|1] [S]</c>: stand 1 m behind the nearest remote player (same height) first.</item>
    /// </list>
    /// </summary>
    internal static class ReachDev
    {
        private static float F(string[] parts, int i, float def) =>
            parts.Length > i && float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : def;

        public static string Run(string[] parts, ENT_Player p)
        {
            switch (parts[0])
            {
                case "reach":
                {
                    string which = parts.Length > 1 ? parts[1] : "both";
                    float s = F(parts, 2, 8f);
                    float until = which == "off" ? 0f : Time.unscaledTime + s;
                    bool virt = System.Array.IndexOf(parts, "virtual") > 0;
                    if (which != "1") { PlayerReach.DevHoldUntil[0] = until; PlayerReach.DevVirtual[0] = virt; }
                    if (which != "0") { PlayerReach.DevHoldUntil[1] = until; PlayerReach.DevVirtual[1] = virt; }
                    if (System.Array.IndexOf(parts, "down") > 0 && p != null) GameAccess.SetCamY(p, 75f);   // look down past the feet
                    if (System.Array.IndexOf(parts, "away") > 0 && p != null)
                    {
                        // look away from walls (the vanilla grab memory would grab whatever the cursor hovers)
                        p.SetPlayerRotation(new Vector3(0f, p.transform.eulerAngles.y + 180f, 0f));
                        GameAccess.SetCamY(p, -70f);
                    }
                    return which == "off" ? "released the grab inputs" : $"holding the grab input of hand {which} for {s:0.0} s; {Hands(p)}";
                }
                case "reachinfo": return Hands(p) + " | " + PlayerReach.Describe() + " | " + PlayerGrab.Describe();
                case "grabat":
                case "tpgrabat":
                {
                    string part = parts.Length > 1 ? parts[1] : "legs";
                    int hand = parts.Length > 2 && parts[2] == "1" ? 1 : 0;
                    Plugin.Instance.StartCoroutine(GrabAt(p, part, hand, F(parts, 3, 2f), parts[0] == "tpgrabat"));
                    return $"grabbing the nearest player's {part} with hand {hand}";
                }
            }
            return PouchDev.Run(parts, p);
        }

        internal static string Hands(ENT_Player p)
        {
            if (p == null || p.hands == null) return "no player";
            var sb = new StringBuilder();
            for (int i = 0; i < 2 && i < p.hands.Length; i++)
            {
                var h = p.hands[i];
                bool pressed = false;
                try { var b = InputManager.GetButton(h.fireButton); pressed = b != null && b.Pressed; } catch { }
                sb.Append($"hand{i}[{h.fireButton} pressed={pressed} free={h.IsFree()} state={h.interactState} item={(h.inventoryHand?.currentItem != null ? h.inventoryHand.currentItem.prefabName : "-")} holds={(PlayerGrab.HeldPeer(h) != NetConst.InvalidPeer ? PlayerGrab.NameOf(PlayerGrab.HeldPeer(h)) : h.handhold != null ? h.handhold.name : "-")}] ");
            }
            sb.Append("mask=").Append(GrabReach.Describe(PlayerReach.LocalMask));
            return sb.ToString();
        }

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

        /// <summary>Height fraction of a part on the body capsule (0 = feet, 1 = top).</summary>
        private static float PartHeight(string part) => part == "head" ? 0.9f : part == "body" ? 0.6f : 0.2f;

        private static Vector3 Target(PlayerGrabBody b, string part)
        {
            var c = b.Col;
            float h = c.height;
            Vector3 bottom = b.transform.TransformPoint(c.center - Vector3.up * (h * 0.5f));
            return bottom + Vector3.up * (h * PartHeight(part));
        }

        private static void Aim(ENT_Player p, Vector3 target)
        {
            var cam = p.cam.transform;
            var d = target - cam.position;
            var flat = new Vector3(d.x, 0f, d.z);
            if (flat.sqrMagnitude > 1e-4f) p.SetPlayerRotation(new Vector3(0f, Quaternion.LookRotation(flat).eulerAngles.y, 0f));
            float pitch = -Mathf.Atan2(d.y, flat.magnitude) * Mathf.Rad2Deg;
            GameAccess.SetCamY(p, pitch);
        }

        private static IEnumerator GrabAt(ENT_Player p, string part, int hand, float seconds, bool teleport)
        {
            var b = Nearest(p);
            if (b == null) { CtLog.Info("[Dev] grabat: no grab body"); yield break; }
            if (teleport)
            {
                RemotePlayers.All.TryGetValue(b.Peer, out var rp);
                var fwd = rp?.Avatar != null ? rp.Avatar.Forward : Vector3.forward;
                fwd.y = 0f; fwd = fwd.sqrMagnitude > 1e-4f ? fwd.normalized : Vector3.forward;
                // behind the supporter at the same height (standing next to a standing supporter), 1.0 m back
                p.Teleport(b.transform.position - fwd * 1.0f + Vector3.up * 0.05f);
                yield return null;
            }
            bool can = PlayerGrab.CanGrab(b.Peer, out string why);
            CtLog.Info($"[Dev] grabat: {part} of {PlayerGrab.NameOf(b.Peer)} with hand {hand}; local rule: {(can ? "allowed" : "refused (" + why + ")")}; supporter mask {GrabReach.Describe(PlayerReach.Table.MaskOf(b.Peer))}");
            float until = Time.unscaledTime + seconds;
            PlayerReach.DevHoldUntil[hand] = until;
            PlayerReach.DevVirtual[hand] = false;
            var h = p.hands[hand];
            bool grabbed = false;
            while (Time.unscaledTime < until && p != null && b != null)
            {
                Aim(p, Target(b, part));
                if (PlayerGrab.HeldPeer(h) == b.Peer) { grabbed = true; break; }
                yield return null;
            }
            if (!grabbed)
            {
                PlayerReach.DevHoldUntil[hand] = 0f;
                CtLog.Info($"[Dev] grabat: no grab after {seconds:0.0} s (the cursor never offered {PlayerGrab.NameOf(b.Peer)}): {Hands(p)}");
                yield break;
            }
            // keep the input held while hanging (vanilla lets go on button up); report where the hold landed
            PlayerReach.DevHoldUntil[hand] = Time.unscaledTime + 3600f;
            var hold = h.GetHoldWorldPosition();
            var c = b.Col;
            Vector3 bottom = b.transform.TransformPoint(c.center - Vector3.up * (c.height * 0.5f));
            float frac = (hold.y - bottom.y) / Mathf.Max(0.01f, c.height);
            CtLog.Info($"[Dev] grabat: hand {hand} holds {PlayerGrab.NameOf(b.Peer)} at {frac:0.00} of the body height ({part}); {PlayerGrabDev.State(p)}");
        }
    }

    /// <summary>
    /// Dev only: <c>reach</c> / <c>grabat</c> hold the game's own grab input of a hand (InputManager button "Pressed"),
    /// so the vanilla interact code sees a held mouse button. Does nothing unless a dev hold is running.
    /// </summary>
    [HarmonyPatch(typeof(InputManager), nameof(InputManager.UpdateInputs))]
    internal static class ReachDevInputPatch
    {
        private static readonly bool[] _was = new bool[2];

        private static void Postfix()
        {
            var p = ENT_Player.playerObject;
            if (p == null || p.hands == null || p.hands.Length < 2) return;
            float now = Time.unscaledTime;
            for (int i = 0; i < 2; i++)
            {
                bool on = now < PlayerReach.DevHoldUntil[i] && !PlayerReach.DevVirtual[i];
                if (!on && !_was[i]) continue;
                InputManager.ButtonInput b = null;
                try { b = InputManager.GetButton(p.hands[i].fireButton); } catch { }
                if (b == null) continue;
                if (on) b.Pressed = true;   // held, not a fresh click: the vanilla grab memory grabs what the cursor hovers
                else b.Up = true;   // the hold ended: a button release, like letting go of the mouse
                _was[i] = on;
            }
        }
    }
}
