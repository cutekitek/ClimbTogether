using System;
using System.Text;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Dev
{
    internal static class AbyssDev
    {
        public static string TeleportIntoZone(ENT_Player player, string frag, float fz)
        {
            UT_TriggerZone best = null; float bd = float.MaxValue;
            foreach (var z in UnityEngine.Object.FindObjectsByType<UT_TriggerZone>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (z == null || z.name.IndexOf(frag, StringComparison.OrdinalIgnoreCase) < 0) continue;
                float d = (z.transform.position - player.transform.position).sqrMagnitude;
                if (d < bd) { bd = d; best = z; }
            }
            if (best == null) return "no active trigger zone named " + frag;
            var col = best.GetComponent<Collider>();
            Vector3 dest;
            if (col != null) { var b = col.bounds; dest = new Vector3(b.center.x, b.min.y + 0.3f, b.center.z); }
            else dest = best.transform.position;
            dest += best.transform.forward * fz;
            player.Teleport(dest);
            return $"teleported into zone '{best.name}' at {dest} (bounds {(col != null ? col.bounds.ToString() : "-")}, level {LevelSpace.LevelOf(best.transform)})";
        }

        public static string Zones(Vector3 from, float r)
        {
            var sb = new StringBuilder();
            foreach (var z in UnityEngine.Object.FindObjectsByType<UT_TriggerZone>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (z == null || (z.transform.position - from).sqrMagnitude > r * r) continue;
                var col = z.GetComponent<Collider>();
                StaticIds.TryGet(z.transform, out var id);
                sb.Append($"\n  {z.name} {id} bounds={(col != null ? col.bounds.ToString() : "-")} runOnce={z.runOnce} hasRun={GameFields.TriggerZoneHasRun(z)} gated={Game.Interact.Doors.IsGated(z)}");
            }
            foreach (var d in UnityEngine.Object.FindObjectsByType<UT_Door>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (d == null || (d.transform.position - from).sqrMagnitude > r * r) continue;
                var col = d.GetComponent<Collider>();
                sb.Append($"\n  door {d.name} pos={d.transform.position} bounds={(col != null ? col.bounds.ToString() : "-")} open={d.IsOpen()} startOpen={d.startOpen}");
            }
            var wl = WorldLoader.instance;
            if (wl != null)
                foreach (var b in Game.World.WorldAccess.Branches(wl))
                    for (int i = 0; b.levelTracker != null && i < b.levelTracker.Count; i++)
                    {
                        var li = b.levelTracker[i];
                        var ml = li?.GetLevel();
                        if (ml == null) continue;
                        sb.Append($"\n  level {b.id}[{i}] {ml.name} net={LevelSpace.LevelOf(ml.transform)} entrance={(ml.GetLevelEntrance() != null ? ml.GetLevelEntrance().position.ToString() : "-")} exit={(ml.GetLevelExit() != null ? ml.GetLevelExit().position.ToString() : "-")} spawn={ml.GetSpawnPosition()} lod={(li.spawnedLOD != null ? li.spawnedLOD.name + (li.spawnedLOD.activeSelf ? "(shown)" : "") : "-")} loaded={li.loaded}");
                    }
            return sb.ToString();
        }

        private static Vector3? _lookedAt;

        public static string TeleportToEntrance(ENT_Player player, string frag, float fwd)
        {
            var wl = WorldLoader.instance;
            if (wl == null) return "no world";
            foreach (var b in Game.World.WorldAccess.Branches(wl))
                if (b.levelTracker != null)
                    foreach (var li in b.levelTracker)
                    {
                        var ml = li?.GetLevel();
                        if (ml == null || ml.name.IndexOf(frag, StringComparison.OrdinalIgnoreCase) < 0 || ml.GetLevelEntrance() == null) continue;
                        var en = ml.GetLevelEntrance();
                        var ex = ml.GetLevelExit();
                        var dir = ex != null ? ex.position - en.position : en.forward;
                        dir.y = 0f;
                        dir = dir.sqrMagnitude > 0.01f ? dir.normalized : Vector3.forward;
                        var dest = en.position + dir * fwd + Vector3.up;
                        player.Teleport(dest);
                        return $"teleported to the entrance of {ml.name} at {dest}";
                    }
            return "no level matching " + frag;
        }

        public static string LookAtNamed(ENT_Player player, string frag)
        {
            Transform best = null; float bd = float.MaxValue;
            foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
            {
                if (t == null || !t.gameObject.scene.IsValid() || t.name.IndexOf(frag, StringComparison.OrdinalIgnoreCase) < 0) continue;
                float d = (t.position - player.transform.position).sqrMagnitude;
                if (d < bd) { bd = d; best = t; }
            }
            if (best == null) return "nothing named " + frag;
            _lookedAt = best.position;
            Face(player, best.position);
            return $"looking at '{best.name}' at {best.position} ({Mathf.Sqrt(bd):F0} m, active={best.gameObject.activeInHierarchy})";
        }

        public static string LookBack(ENT_Player player)
        {
            if (_lookedAt == null) return "nothing remembered";
            Face(player, _lookedAt.Value);
            return $"looking back at {_lookedAt.Value}";
        }

        public static string AimAt(ENT_Player player, string frag)
        {
            var cam = Camera.main;
            if (player == null || cam == null) return "no player/camera";
            Transform best = null; float bd = float.MaxValue;
            foreach (var t in UnityEngine.Object.FindObjectsByType<Transform>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (t == null || t.name.IndexOf(frag, StringComparison.OrdinalIgnoreCase) < 0 || t.GetComponentInParent<ENT_Player>() != null) continue;
                float d = (t.position - player.transform.position).sqrMagnitude;
                if (d < bd) { bd = d; best = t; }
            }
            if (best == null) return "nothing named " + frag;
            var c = best.GetComponentInChildren<Collider>();
            Vector3 at = c != null ? c.bounds.center : best.position;
            var dir = at - cam.transform.position;
            float yaw = Quaternion.LookRotation(new Vector3(dir.x, 0f, dir.z)).eulerAngles.y;
            float pitch = -Mathf.Atan2(dir.y, new Vector2(dir.x, dir.z).magnitude) * Mathf.Rad2Deg;
            player.SetPlayerRotation(new Vector3(pitch, yaw, 0f));
            return $"aiming at '{best.name}' at {at} ({dir.magnitude:F1} m, pitch {pitch:F0})";
        }

        private static void Face(ENT_Player player, Vector3 at)
        {
            var dir = at - player.transform.position;
            player.SetPlayerRotation(new Vector3(0f, Quaternion.LookRotation(new Vector3(dir.x, 0f, dir.z)).eulerAngles.y, 0f));
        }

        public static string Components(string typeName)
        {
            var sb = new StringBuilder();
            int n = 0;
            foreach (var c in UnityEngine.Object.FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (c == null || c.GetType().Name != typeName) continue;
                n++;
                if (n > 30) continue;
                var root = c.transform.root;
                sb.Append($"\n  {c.name} pos={c.transform.position} parent={(c.transform.parent != null ? c.transform.parent.name : "-")} root={root.name} level={LevelSpace.LevelOf(c.transform)} active={c.gameObject.activeInHierarchy}");
            }
            return $"{n} {typeName}" + sb;
        }

        public static string Fissures()
        {
            var sb = new StringBuilder($"hasCheated={CommandConsole.hasCheated} ");
            foreach (var f in UnityEngine.Object.FindObjectsByType<ENV_WarpFissure>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                if (f != null) sb.Append($"| {f.name}@{f.transform.position} state={Game.Interact.WorldDevices.FissureStateOf(f)} open={f.fissureOpen:F2} ");
            return sb.ToString();
        }

        public static string Skyboxes()
        {
            var sb = new StringBuilder();
            var list = WorldLoader.SkyboxManager.activeSkyboxes;
            sb.Append($"{list?.Count ?? 0} active: ");
            if (list != null) foreach (var s in list) sb.Append(s != null ? $"{s.name}@{s.transform.position} active={s.activeInHierarchy}; " : "null; ");
            foreach (var s in UnityEngine.Object.FindObjectsByType<UT_Skybox>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                if (s != null) sb.Append($"| UT_Skybox {s.name} parent={(s.transform.parent != null ? s.transform.parent.name : "-")} active={s.gameObject.activeInHierarchy} ");
            return sb.ToString();
        }
    }
}
