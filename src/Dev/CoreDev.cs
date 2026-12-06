using System;
using System.Collections.Generic;
using System.Text;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Dev
{
    internal static class CoreDev
    {
        public static string HitBreak(ENT_Player player, string frag, float amount)
        {
            if (player == null) return "no local player";
            UT_Damage best = null; float bd = float.MaxValue;
            foreach (var d in UnityEngine.Object.FindObjectsByType<UT_Damage>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (d == null || d.name.IndexOf(frag, StringComparison.OrdinalIgnoreCase) < 0) continue;
                float dist = (d.transform.position - player.transform.position).sqrMagnitude;
                if (dist < bd) { bd = dist; best = d; }
            }
            if (best == null) return "no active UT_Damage named " + frag;
            var info = Damageable.DamageInfo.CreateDamageInfo(amount, "Melee", new List<string> { "player" }, player);
            info.position = best.transform.position;
            info.sourceObject = player.gameObject;
            bool killed = best.Damage(info);
            return $"hit '{best.name}' ({Mathf.Sqrt(bd):0.0} m) for {amount:0.##}: health {best.health:0.##} dead={Game.Interact.Breakables.Dead(best)} killedNow={killed}";
        }

        public static string BoxState(string frag)
        {
            var sb = new StringBuilder();
            foreach (var d in UnityEngine.Object.FindObjectsByType<UT_Damage>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (d == null || d.name.IndexOf(frag, StringComparison.OrdinalIgnoreCase) < 0) continue;
                StaticIds.TryGet(d.transform, out var id);
                sb.Append($" [{d.name} {id} health={d.health:0.##} dead={Game.Interact.Breakables.Dead(d)}");
                var tg = d.GetComponent<UT_Toggle>();
                if (tg != null)
                {
                    sb.Append($" toggle={tg.active}{(tg.locked ? "(locked)" : "")}");
                    int closed = 0, total = 0;
                    for (int i = 0; i < tg.activateEvent.GetPersistentEventCount(); i++)
                    {
                        if (!(tg.activateEvent.GetPersistentTarget(i) is UT_ActivatableController ac)) continue;
                        foreach (var door in ac.GetComponentsInChildren<UT_Door>(true)) { total++; if (!door.IsOpen()) closed++; }
                    }
                    sb.Append($" bollards closed={closed}/{total}");
                }
                sb.Append(']');
            }
            return sb.Length == 0 ? "no UT_Damage named " + frag : sb.ToString();
        }

        public static string HitGlass(ENT_Player player, float amount)
        {
            if (player == null) return "no local player";
            FX_Glass best = null; float bd = float.MaxValue;
            foreach (var g in UnityEngine.Object.FindObjectsByType<FX_Glass>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (g == null) continue;
                float dist = (g.transform.position - player.transform.position).sqrMagnitude;
                if (dist < bd) { bd = dist; best = g; }
            }
            if (best == null) return "no active FX_Glass";
            var col = best.GetComponent<Collider>();
            var info = Damageable.DamageInfo.CreateDamageInfo(amount, "Melee", new List<string> { "player" }, player);
            info.position = col != null ? col.bounds.center : best.transform.position;
            info.sourceObject = player.gameObject;
            best.Damage(info);
            StaticIds.TryGet(best.transform, out var id);
            return $"hit glass '{best.name}' {id} ({Mathf.Sqrt(bd):0.0} m) for {amount:0.##}: {GlassState(best)}";
        }

        private static string GlassState(FX_Glass g)
        {
            object n = null, h = null;
            try { n = HarmonyLib.AccessTools.Method(typeof(FX_Glass), "ShatteredGlassCount")?.Invoke(g, null); } catch { }
            try { h = HarmonyLib.AccessTools.Field(typeof(FX_Glass), "health")?.GetValue(g); } catch { }
            return $"shattered={n ?? "?"} health={h ?? "?"}";
        }

        public static string GlassStates(ENT_Player player)
        {
            var sb = new StringBuilder();
            foreach (var g in UnityEngine.Object.FindObjectsByType<FX_Glass>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (g == null || (player != null && Vector3.Distance(g.transform.position, player.transform.position) > 40f)) continue;
                StaticIds.TryGet(g.transform, out var id);
                sb.Append($" [{g.name} {id} {GlassState(g)}]");
            }
            return sb.Length == 0 ? "no glass within 40 m" : sb.ToString();
        }

        public static string Walls()
        {
            var sb = new StringBuilder();
            foreach (var w in UnityEngine.Object.FindObjectsByType<DEN_Deathwall>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (w == null) continue;
                var n = w.GetComponent<Game.Entities.DeathwallNet>();
                ushort lvl = LevelSpace.LevelOf(w.transform);
                Vector3 local = lvl != LevelSpace.NoLevel ? LevelSpace.ToLocal(lvl, w.transform.position) : w.transform.position;
                sb.Append($" [{w.name} L{lvl} active={w.gameObject.activeInHierarchy} started={(n != null && n.Started)} idx={w.pointIndex} local=({local.x:0.0},{local.y:0.0},{local.z:0.0})]");
            }
            return sb.Length == 0 ? "no deathwalls" : sb.ToString();
        }
    }
}
