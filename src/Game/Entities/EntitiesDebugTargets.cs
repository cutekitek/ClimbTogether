using System.Collections.Generic;
using System.Text;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    public static partial class EntitiesDebug
    {
        /// <summary>
        /// For every AI entity within <paramref name="radius"/> of <paramref name="near"/>: "name → target", one per line.
        /// Target = <c>AIGameEntity.target</c> (what attacks / movement use), falling back to
        /// <c>targetComponent.target.targetTransform</c>; shown as "local player", "proxy of peer N", another object's
        /// name, or "none". Also tags each entity as [auth] (simulated here) or [puppet].
        /// </summary>
        public static string Targets(Vector3 near, float radius)
        {
            var sb = new StringBuilder();
            var all = Object.FindObjectsByType<AIGameEntity>(FindObjectsSortMode.None);
            var list = new List<(float d, AIGameEntity ai)>();
            float r2 = radius * radius;
            foreach (var ai in all)
            {
                if (ai == null || ai.dead) continue;
                float d = (ai.transform.position - near).sqrMagnitude;
                if (d <= r2) list.Add((d, ai));
            }
            list.Sort((a, b) => a.d.CompareTo(b.d));
            sb.Append("targets within ").Append(radius.ToString("0")).Append("m: ").Append(list.Count);
            foreach (var (d, ai) in list)
            {
                Transform t = ai.target;
                string src = "target";
                if (t == null && ai.targetComponent?.target != null) { t = ai.targetComponent.target.targetTransform; src = "targetComponent"; }
                var net = EntityNet.Of(ai);
                string role = net == null ? (Net.Active ? "[local]" : "") : net.HasAuthority ? "[auth]" : "[puppet]";
                sb.Append('\n').Append(ai.name).Append(' ').Append(role).Append(" (").Append(Mathf.Sqrt(d).ToString("0.0")).Append("m) → ")
                  .Append(Describe(t));
                if (t != null && src != "target") sb.Append(" (via ").Append(src).Append(')');
            }
            return sb.ToString();
        }

        private static string Describe(Transform t)
        {
            if (t == null) return "none";
            var p = AIPlayer.ForTransform(t);
            if (p != null) return p.IsLocal ? $"local player (peer {p.Peer})" : $"proxy of peer {p.Peer} ({p.Name})";
            var lp = ENT_Player.GetPlayer();
            if (lp != null && (t == lp.transform || t.IsChildOf(lp.transform))) return "local player";
            return t.name;
        }
    }
}
