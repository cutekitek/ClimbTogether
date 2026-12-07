using System;
using System.Collections;
using System.Linq;
using System.Text;
using ClimbTogether.Game.Interact;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Dev
{
    internal static class LeverDev
    {
        private static readonly AccessTools.FieldRef<CL_HoldLever, float> Target = AccessTools.FieldRefAccess<CL_HoldLever, float>("targetAngle");
        private static readonly AccessTools.FieldRef<CL_HoldLever, float> Velocity = AccessTools.FieldRefAccess<CL_HoldLever, float>("angleVelocity");
        private static readonly AccessTools.FieldRef<CL_HoldLever, float> GrabStart = AccessTools.FieldRefAccess<CL_HoldLever, float>("grabStartAngle");
        private static readonly AccessTools.FieldRef<CL_HoldLever, float> Accumulated = AccessTools.FieldRefAccess<CL_HoldLever, float>("accumulatedAngle");
        private static readonly AccessTools.FieldRef<CL_HoldButton, System.Collections.Generic.List<ENT_Player.Hand>> Hands = AccessTools.FieldRefAccess<CL_HoldButton, System.Collections.Generic.List<ENT_Player.Hand>>("hands");

        public static string Run(string[] parts, ENT_Player p)
        {
            if (parts == null || parts.Length == 0) return null;
            string frag = parts.Length > 1 ? parts[1] : "";
            switch (parts[0])
            {
                case "levers":
                {
                    var sb = new StringBuilder();
                    foreach (var lv in All(frag, true)) sb.Append(" [").Append(State(lv)).Append(']');
                    return sb.Length == 0 ? "no CL_HoldLever matching '" + frag + "'" : sb.ToString();
                }
                case "tplever":
                {
                    var lv = Nearest(p, frag);
                    if (p == null || lv == null) return "no player / no lever matching '" + frag + "'";
                    float dist = DevArgs.F(parts, 2, 1.2f);
                    var dest = lv.transform.position + Vector3.ProjectOnPlane(Camera.main.transform.position - lv.transform.position, Vector3.up).normalized * dist;
                    p.Teleport(dest + Vector3.down * 0.8f);
                    return $"teleported near '{Path(lv)}' -> {dest}";
                }
                case "turnlever":
                {
                    var lv = Nearest(p, frag);
                    if (p == null || lv == null) return "no player / no lever matching '" + frag + "'";
                    float delta = DevArgs.F(parts, 2, 90f), secs = DevArgs.F(parts, 3, 2f);
                    p.StartCoroutine(Turn(p, lv, delta, secs));
                    return $"turning '{Path(lv)}' by {delta:0} deg over {secs:0.#} s: {State(lv)}";
                }
                case "levertrack":
                {
                    var lv = Nearest(p, frag);
                    if (p == null || lv == null) return "no player / no lever matching '" + frag + "'";
                    p.StartCoroutine(Track(lv, DevArgs.F(parts, 2, 10f), DevArgs.F(parts, 3, 0.5f)));
                    return "tracking " + Path(lv);
                }
                default: return null;
            }
        }

        private static IEnumerator Turn(ENT_Player p, CL_HoldLever lv, float delta, float secs)
        {
            var hand = p.hands[0];
            var info = Clickable.InteractionInfo.CreateNewInfo(p, hand, "dev");
            info.interactionPoint = lv.transform.position + lv.transform.up * 0.2f;
            lv.Interact(info);
            CtLog.Info($"[Dev] turnlever '{lv.name}': grabbed, {State(lv)}");
            float done = 0f;
            while (lv != null && done < secs)
            {
                float step = delta * Mathf.Min(Time.deltaTime, secs - done) / secs;
                done += Time.deltaTime;
                if (lv.rotationMode == CL_HoldLever.RotationMode.Limited) GrabStart(lv) += step;
                else Accumulated(lv) += step;
                yield return null;
            }
            if (lv == null) yield break;
            lv.StopInteract(p, hand, "");
            CtLog.Info($"[Dev] turnlever '{lv.name}': released, {State(lv)}");
        }

        private static IEnumerator Track(CL_HoldLever lv, float secs, float every)
        {
            float end = Time.time + secs;
            while (lv != null && Time.time < end)
            {
                CtLog.Info($"[Dev] levertrack '{lv.name}': {State(lv)}");
                yield return new WaitForSeconds(every);
            }
        }

        private static string State(CL_HoldLever lv) =>
            $"{Path(lv)} mode={lv.rotationMode} cur={GameFields.HoldLeverAngle(lv):0.0} tgt={Target(lv):0.0} vel={Velocity(lv):0.0} range={lv.minAngle:0}..{lv.maxAngle:0} maxDps={lv.maxDegreesPerSecond:0} smooth={lv.smoothing:0.##} locked={lv.locked} active={lv.isActiveAndEnabled} hands={Hands(lv).Count} snaps={(lv.snapPoints == null ? "-" : string.Join(",", lv.snapPoints.Select(s => $"{s.angle:0}{(s.isActive ? "*" : "")}")))} out={lv.angleOutput?.GetPersistentEventCount() ?? 0}/{lv.angleDeltaOutput?.GetPersistentEventCount() ?? 0} pos={lv.transform.position}";

        private static string Path(Component c)
        {
            var s = c.name;
            for (var t = c.transform.parent; t != null && s.Length < 160; t = t.parent) s = t.name + "/" + s;
            return s;
        }

        private static System.Collections.Generic.IEnumerable<CL_HoldLever> All(string frag, bool inactive = false) =>
            UnityEngine.Object.FindObjectsByType<CL_HoldLever>(inactive ? FindObjectsInactive.Include : FindObjectsInactive.Exclude, FindObjectsSortMode.None)
                .Where(l => l != null && Path(l).IndexOf(frag, StringComparison.OrdinalIgnoreCase) >= 0);

        private static CL_HoldLever Nearest(ENT_Player p, string frag)
        {
            var from = p != null ? p.transform.position : Vector3.zero;
            return All(frag).OrderBy(l => (l.transform.position - from).sqrMagnitude).FirstOrDefault();
        }
    }
}
