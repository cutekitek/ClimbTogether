using System;
using System.Text;
using ClimbTogether.Game.Players;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Game.Entities
{
    /// <summary>Dev actions of the Core play-test pass (contact drones, turret deaths, host-dead targeting).</summary>
    public static partial class EntitiesDebug
    {
        /// <summary><c>proxyinfo</c>: layers, tags and colliders of the local player and the remote proxies.</summary>
        public static string ProxyInfo()
        {
            var sb = new StringBuilder();
            var lp = ENT_Player.GetPlayer();
            if (lp != null)
            {
                sb.Append($"local {lp.name} layer={LayerMask.LayerToName(lp.gameObject.layer)} dead={lp.dead} tags=[{string.Join(",", lp.GetComponent<ObjectTagger>()?.tags ?? new System.Collections.Generic.List<string>())}]");
                foreach (var c in lp.GetComponentsInChildren<Collider>(true))
                    sb.Append($"\n  col {c.GetType().Name} on {c.name} layer={LayerMask.LayerToName(c.gameObject.layer)} trigger={c.isTrigger} enabled={c.enabled}");
            }
            foreach (var p in PlayerRegistry.All)
            {
                if (p.IsLocal || !(p.Entity is RemotePlayerProxy proxy)) continue;
                sb.Append($"\nproxy #{p.Peer} layer={LayerMask.LayerToName(proxy.gameObject.layer)} alive={p.Alive} tags=[{string.Join(",", proxy.GetComponent<ObjectTagger>()?.tags ?? new System.Collections.Generic.List<string>())}]");
                foreach (var c in proxy.GetComponents<Collider>())
                    sb.Append($"\n  col {c.GetType().Name} trigger={c.isTrigger} enabled={c.enabled} exclude={c.excludeLayers.value:X}");
            }
            return sb.ToString();
        }

        private static AIGameEntity NearestAi(Vector3 from, string frag)
        {
            AIGameEntity best = null; float bd = float.MaxValue;
            foreach (var e in UnityEngine.Object.FindObjectsByType<AIGameEntity>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (e == null || e.name.IndexOf(frag ?? "", StringComparison.OrdinalIgnoreCase) < 0) continue;
                float d = (e.transform.position - from).sqrMagnitude;
                if (d < bd) { bd = d; best = e; }
            }
            return best;
        }

        /// <summary><c>hitpart ENTITY PART [amount]</c>: the local player hits a hitbox (name fragment) of the nearest entity
        /// (name fragment) through ENT_Hitbox.Damage, as a gun shot would (puppets forward it to the authority).</summary>
        public static string HitPart(ENT_Player player, string entFrag, string partFrag, float amount)
        {
            var e = NearestAi(player.transform.position, entFrag);
            if (e == null) return "no entity matching " + entFrag;
            ENT_Hitbox hb = null;
            foreach (var h in e.GetComponentsInChildren<ENT_Hitbox>(true))
                if (h != null && h.name.IndexOf(partFrag ?? "", StringComparison.OrdinalIgnoreCase) >= 0) { hb = h; break; }
            if (hb == null) return $"{e.name} has no hitbox matching {partFrag}";
            var info = Damageable.DamageInfo.CreateDamageInfo(amount, "bullet");
            info.sourceEntity = player;
            info.position = hb.transform.position;
            bool r = hb.Damage(info);
            var net = EntityNet.Of(e);
            return $"hit {e.name}/{hb.name} for {amount} ({(net == null ? "local" : net.HasAuthority ? "authority" : "puppet: forwarded")}) -> {r}, part health {hb.health:0.0}";
        }

        /// <summary><c>lookent FRAG</c>: turn the local view toward the nearest entity whose name contains FRAG.</summary>
        public static string LookAtEntity(ENT_Player player, string frag)
        {
            var e = NearestAi(player.transform.position, frag);
            if (e == null) return "no entity matching " + frag;
            var dir = e.transform.position - player.transform.position;
            player.SetPlayerRotation(new Vector3(0f, Quaternion.LookRotation(new Vector3(dir.x, 0f, dir.z)).eulerAngles.y, 0f));
            return $"looking at {e.name} ({dir.magnitude:0.0} m)";
        }

        /// <summary><c>turretstate</c>: dead / active / knocked / death fx / parts of every turret.</summary>
        public static string TurretState()
        {
            var sb = new StringBuilder();
            foreach (var t in UnityEngine.Object.FindObjectsByType<DEN_Turret>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                var net = EntityNet.Of(t) as TurretNet;
                sb.Append($"\n{t.name} at {t.transform.position} dead={t.dead} active={t.active} knocked={TurretNet.IsKnockedOver(t)} deathFx={(net != null ? net.DeathFx.ToString() : "?")} {(net == null ? "" : net.HasAuthority ? "[auth]" : "[puppet]")}");
                foreach (var hb in t.GetComponentsInChildren<ENT_Hitbox>(true))
                    if (hb.independentHealth) sb.Append($" part {hb.name} hp={hb.health:0.0} active={hb.gameObject.activeInHierarchy}");
                foreach (var tr in t.GetComponentsInChildren<Transform>(true))
                    if (tr.name.IndexOf("Broken", StringComparison.OrdinalIgnoreCase) >= 0 || tr.name == "Effects")
                        sb.Append($" {tr.name}:{(tr.gameObject.activeInHierarchy ? "on" : "off")}");
            }
            foreach (var g in UnityEngine.Object.FindObjectsByType<Transform>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                if (g != null && g.parent == null && g.name.StartsWith("DEN_Turret_Gun_Broken")) sb.Append($"\nloose {g.name} at {g.position}");
            return sb.Length == 0 ? " none" : sb.ToString();
        }

        public static string Encounters() => EncounterZones.Describe() + $" | proxy contact capsules {ProxyContact.Bodies}, retargets {Targeting.Retargets}";

        /// <summary><c>walls</c>: every scripted deathwall: started (replicated flag), path index, position.</summary>
        public static string Walls()
        {
            var sb = new StringBuilder();
            foreach (var w in UnityEngine.Object.FindObjectsByType<DEN_Deathwall>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                var n = w.GetComponent<DeathwallNet>();
                sb.Append($"\n{w.name} active={w.gameObject.activeInHierarchy} started={(n != null ? n.Started.ToString() : "?")} index={w.pointIndex} pos={w.transform.position} level={LevelSpace.LevelOf(w.transform)}");
            }
            return sb.Length == 0 ? " none" : sb.ToString();
        }

    }
}
