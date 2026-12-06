using System.Text;
using ClimbTogether.Networking;
using UnityEngine;

using ClimbTogether.Game.Entities;

namespace ClimbTogether.Dev
{
    internal static partial class EntityProbe
    {
        private static BarnacleNet NearestBarnacle(Vector3 pos, bool grabbingOnly = false)
        {
            BarnacleNet best = null; float bd = float.MaxValue;
            foreach (var b in BarnacleNet.AllBarnacles)
            {
                if (b == null || b.Barnacle == null || b.Barnacle.dead || b.Tongues == null) continue;
                if (grabbingOnly && Grabbing(b) < 0) continue;
                float d = (b.transform.position - pos).sqrMagnitude;
                if (d < bd) { bd = d; best = b; }
            }
            return best;
        }

        private static int Grabbing(BarnacleNet b)
        {
            for (int i = 0; i < b.Tongues.Count; i++)
                if (b.Tongues[i] != null && b.Tongues[i].GetState() == Barnacle_Tongue_Core.TongueState.grabbing) return i;
            return -1;
        }

        public static string Barnacles(Vector3 near, float radius)
        {
            var sb = new StringBuilder();
            foreach (var b in BarnacleNet.AllBarnacles)
            {
                if (b == null || b.Barnacle == null || b.Tongues == null) continue;
                float d = Vector3.Distance(b.transform.position, near);
                if (d > radius) continue;
                sb.Append('\n').Append(b.name).Append(b.HasAuthority ? " [auth]" : " [puppet]").Append(b.IsRegistered ? "" : " (unregistered)")
                  .Append(b.Barnacle.dead ? " dead" : "").Append($" {d:0}m grabsLocal={b.GrabbingLocal}");
                for (int i = 0; i < b.Tongues.Count; i++)
                {
                    var t = b.Tongues[i];
                    if (t == null || t.tongue == null) continue;
                    var g = BarnacleNet.Grabbed(t);
                    sb.Append($"\n   tongue {i}: {t.GetState()} active={t.tongue.gameObject.activeSelf} latched={t.HasLatched()} " +
                              $"len={Vector3.Distance(t.tongue.position, t.GetReachPosition()):0.0} grabbed={(g != null ? g.name : "-")}");
                }
            }
            return sb.Length == 0 ? "no barnacle within " + radius + " m" : sb.ToString();
        }

        public static string TeleportToBarnacle(ENT_Player p)
        {
            if (p == null) return "no local player";
            var b = NearestBarnacle(p.transform.position);
            if (b == null) return "no live barnacle loaded";
            Vector3 dest = b.transform.position + b.transform.forward * 3f;
            foreach (var t in b.Tongues)
            {
                if (t == null || t.tongue == null) continue;
                dest = Vector3.Lerp(t.tongue.position, t.GetReachPosition(), 0.6f);
                if ((dest - t.tongue.position).sqrMagnitude < 1f) dest = t.tongue.position + t.tongue.forward * 2.5f;
                break;
            }
            if (Physics.Raycast(dest, Vector3.down, out var hit, 60f, ~0, QueryTriggerInteraction.Ignore)) dest = hit.point + Vector3.up * 1.1f;
            p.Teleport(dest);
            return $"teleported to barnacle '{b.name}' level {LevelSpace.LevelOf(b.transform)} at {dest}";
        }

        public static string HitGrabbingTongue(ENT_Player p, float amount)
        {
            if (p == null) return "no local player";
            var b = NearestBarnacle(p.transform.position, grabbingOnly: true) ?? NearestBarnacle(p.transform.position);
            if (b == null) return "no barnacle";
            int ti = Grabbing(b);
            if (ti < 0) ti = 0;
            var t = b.Tongues.Count > ti ? b.Tongues[ti] : null;
            var parts = BarnacleNet.Parts(t);
            if (parts == null || parts.Count == 0 || parts[0] == null) return $"{b.name}: tongue {ti} has no UT_Damage";
            var d = parts[0];
            var info = Damageable.DamageInfo.CreateDamageInfo(amount, "Melee");
            info.tags.Add("player");
            info.sourceEntity = p;
            info.sourceObject = p.gameObject;
            info.position = d.transform.position;
            bool killed = d.Damage(info);
            return $"hit {b.name} tongue {ti} ({t.GetState()}) for {amount}: {(b.HasAuthority ? $"applied, health {d.health:0.##}, killed={killed}" : "forwarded to host")}";
        }

        public static string ClearGrapple(ENT_Player p)
        {
            if (p == null) return "no local player";
            p.ClearGrapple();
            return "ClearGrapple called; barnacle releases sent " + BarnacleSync.ReleasesSent;
        }
    }
}
