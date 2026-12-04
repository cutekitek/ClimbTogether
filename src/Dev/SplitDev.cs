using System;
using System.Globalization;
using System.Text;
using ClimbTogether.Game.Interact;
using ClimbTogether.Networking;
using UnityEngine;

namespace ClimbTogether.Dev
{
    /// <summary>
    /// Dev actions for players split across areas (the Rho artifact chambers of the Endless break rooms, see
    /// Game/Interact/PrivateChambers.cs), reached from DevModule's <c>default:</c> branch. Returns null for an action it
    /// does not know.
    /// <list type="bullet">
    /// <item><c>chamberdump NameFrag</c>: hierarchy + wiring of every chamber prefab (M_Chamber) whose name contains it
    /// -> ct-logs/chamberdump-NameFrag.txt.</item>
    /// <item><c>portal</c>: the nearest Rho monolith portal (per-player chamber loader): active, button, chamber, areas.</item>
    /// <item><c>tpportal</c>: stand in front of the nearest portal, looking at it (activates a portal the break room's spawn
    /// chance switched off: isolated test saves lack the ACH_GETARTIFACT flag).</item>
    /// <item><c>pressportal</c>: press the nearest portal's button (as the player would; makes it interactable first).</item>
    /// <item><c>leavechamber</c>: press the item giver of the chamber the local player is in (artifact + leave), else
    /// LeaveChamber.</item>
    /// <item><c>radii [R]</c>: player trigger radii within R m (default 120, inactive levels included): vicinity, run once,
    /// has run, distance of every player, gated.</item>
    /// <item><c>doorsat NameFrag</c>: every UT_Door whose name contains it (any distance, inactive included): open, position,
    /// level.</item>
    /// <item><c>areas</c>: who is in which area (world / chamber), what is drawn here.</item>
    /// </list>
    /// </summary>
    internal static class SplitDev
    {
        public static string Run(string[] parts, ENT_Player p)
        {
            switch (parts[0])
            {
                case "chamberdump": return ChamberDump(parts.Length > 1 ? parts[1] : "RC_Artifact");
                case "portal": return Portal(p, null);
                case "tpportal": return Portal(p, "tp");
                case "pressportal": return Portal(p, "press");
                case "leavechamber": return LeaveChamber();
                case "radii": return Radii(p, parts.Length > 1 ? float.Parse(parts[1], CultureInfo.InvariantCulture) : 120f);
                case "doorsat": return DoorsAt(parts.Length > 1 ? parts[1] : "Door");
                case "areas": return SplitAreasDebug.Describe() + " | " + Game.Interact.Doors.Describe();
                case "tpgen": return TeleportGenerate(p, parts.Length > 1 ? parts[1] : "Breakroom");
            }
            return null;
        }

        /// <summary>
        /// <c>tpgen NameFrag</c>: travel through an Endless run. If a level whose name contains NameFrag exists, teleport to
        /// its spawn (break rooms: the respawn spot); already in it: nothing. Otherwise teleport to the newest level, so
        /// that generation continues (host: vanilla; client: the host continues for remote players). Repeat it.
        /// </summary>
        private static string TeleportGenerate(ENT_Player p, string frag)
        {
            if (p == null || p.dead) return "no living local player";
            M_Level match = null, newest = null; ushort matchId = 0, newestId = 0;
            foreach (var kv in LevelSpace.Levels)
            {
                if (AreaRules.IsChamberLevel(kv.Key) || kv.Value == null) continue;
                var ml = kv.Value.GetComponent<M_Level>();
                if (ml == null) continue;
                if (ml.name.IndexOf(frag, StringComparison.OrdinalIgnoreCase) >= 0 && (match == null || kv.Key < matchId)) { match = ml; matchId = kv.Key; }
                if (newest == null || kv.Key > newestId) { newest = ml; newestId = kv.Key; }
            }
            ushort here = PlayerRegistry.Local != null ? PlayerRegistry.Local.Level : (ushort)0;
            if (match != null && here == matchId) return $"already in {match.name} (level {matchId})";
            var target = match ?? newest;
            if (target == null) return "no levels";
            var pos = target.safeArea ? Game.Players.Breakrooms.SpawnPoint(target, out _) : target.GetSpawnPosition();
            p.Teleport(pos);
            return $"{(match != null ? "arrived in" : "pushing on to newest")} {target.name} (level {(match != null ? matchId : newestId)}) at {pos}; {LevelSpace.Levels.Count} levels";
        }

        private static string ChamberDump(string frag)
        {
            var sb = new StringBuilder();
            int n = 0;
            var seen = new System.Collections.Generic.HashSet<string>();
            foreach (var ch in Resources.FindObjectsOfTypeAll<M_Chamber>())
            {
                if (ch == null || ch.gameObject.scene.IsValid() || !seen.Add(ch.name)) continue;
                if (ch.name.IndexOf(frag, StringComparison.OrdinalIgnoreCase) < 0) continue;
                n++;
                sb.Append("CHAMBER ").Append(ch.name).Append('\n');
                LevelProbe.DumpTree(sb, ch.transform, ch.transform, 0, "");
            }
            string file = LevelProbe.OutFile("chamberdump-" + frag + ".txt");
            System.IO.File.WriteAllText(file, sb.ToString());
            return $"{n} chambers -> {file}";
        }

        private static UT_ChamberLoader NearestPortal(Vector3 at)
        {
            UT_ChamberLoader best = null; float bd = float.MaxValue;
            foreach (var l in UnityEngine.Object.FindObjectsByType<UT_ChamberLoader>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (l == null || !l.gameObject.scene.IsValid() || Chambers.IsNetworked(l) || l.GetComponent<CL_Button>() == null) continue;
                float d = (l.transform.position - at).sqrMagnitude;
                if (d < bd) { bd = d; best = l; }
            }
            return best;
        }

        private static string Portal(ENT_Player p, string what)
        {
            if (p == null) return "no local player";
            var l = NearestPortal(p.transform.position);
            if (l == null) return "no monolith portal in the loaded levels";
            var b = l.GetComponent<CL_Button>();
            string extra = "";
            if (what == "tp")
            {
                if (!l.gameObject.activeSelf) { l.gameObject.SetActive(true); extra = " (portal was off: spawn chance; activated here)"; }
                var col = l.GetComponent<Collider>();
                var center = col != null ? col.bounds.center : l.transform.position;
                float r = col != null ? Mathf.Max(col.bounds.extents.x, col.bounds.extents.z) + 1.2f : 1.5f;
                var stand = center + l.transform.forward * r;
                for (int k = 0; k < 8; k++)
                {
                    var dir = Quaternion.Euler(0f, k * 45f, 0f) * l.transform.forward;
                    var cand = new Vector3(center.x, center.y, center.z) + dir * r;
                    if (Physics.Raycast(cand + Vector3.up * 0.5f, Vector3.down, out var hit, 6f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)
                        && !Physics.CheckCapsule(hit.point + Vector3.up * 0.5f, hit.point + Vector3.up * 1.6f, 0.3f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                    { stand = hit.point + Vector3.up * 0.1f; break; }
                }
                p.Teleport(stand);
                var look = center - (stand + Vector3.up * 1.4f);
                float yaw = Quaternion.LookRotation(new Vector3(look.x, 0f, look.z).sqrMagnitude > 0.01f ? new Vector3(look.x, 0f, look.z) : Vector3.forward).eulerAngles.y;
                p.SetPlayerRotation(new Vector3(0f, yaw, 0f));
                extra += $" teleported to {stand}";
            }
            else if (what == "press")
            {
                if (!l.gameObject.activeInHierarchy) return $"portal {l.name} is not active here (used up or spawn chance)";
                b.SetInteractable(true);
                b.Interact();
                extra = " pressed";
            }
            StaticIds.TryGet(l.transform, out var id);
            return $"portal {l.name} {id} at {l.transform.position} active={l.gameObject.activeInHierarchy} button presses={Clickables.Presses(b)} " +
                   $"interactable={b.CanInteract()} localOnly={Computers.IsLocalOnly(b)} private={PrivateChambers.IsPrivateLoader(l)} level={LevelSpace.LevelOf(l.transform)} " +
                   $"| me {p.transform.position}{extra} | {SplitAreasDebug.Describe()}";
        }

        private static string LeaveChamber()
        {
            foreach (var ch in UnityEngine.Object.FindObjectsByType<M_Chamber>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                foreach (var b in ch.GetComponentsInChildren<CL_Button>(false))
                {
                    var ev = b.activeEvent;
                    for (int i = 0; ev != null && i < ev.GetPersistentEventCount(); i++)
                        if (ev.GetPersistentTarget(i) is M_Chamber && ev.GetPersistentMethodName(i) == "LeaveChamber")
                        {
                            b.Interact();
                            return $"pressed {b.name} in {ch.name}; now at {ENT_Player.playerObject.transform.position}";
                        }
                }
                ch.LeaveChamber();
                return $"no item giver in {ch.name}: LeaveChamber";
            }
            return "not in a chamber";
        }

        private static string Radii(ENT_Player p, float r)
        {
            var sb = new StringBuilder();
            var at = p != null ? p.transform.position : Vector3.zero;
            foreach (var pr in UnityEngine.Object.FindObjectsByType<UT_PlayerTriggerRadius>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (pr == null || !pr.gameObject.scene.IsValid() || (pr.transform.position - at).sqrMagnitude > r * r) continue;
                var lvl = pr.GetComponentInParent<M_Level>();
                sb.Append($"\n  {pr.name} [{(lvl != null ? lvl.name : "-")}] at {pr.transform.position} vicinity={pr.playerVicinity} runOnce={pr.runOnce} " +
                          $"hasRun={Game.Interact.Doors.RadiusHasRun(pr)} active={pr.isActiveAndEnabled} gated={!Game.Interact.Doors.RadiusMayRun(pr)} d=");
                foreach (var pl in PlayerRegistry.All)
                    if (pl != null) sb.Append($"{pl.Name}:{Vector3.Distance(pl.Position, pr.transform.position):F1}{(Areas.IsAway(pl) ? "(away)" : "")} ");
            }
            return sb.Length == 0 ? "no radius within " + r : sb.ToString();
        }

        private static string DoorsAt(string frag)
        {
            var sb = new StringBuilder();
            foreach (var d in UnityEngine.Object.FindObjectsByType<UT_Door>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (d == null || !d.gameObject.scene.IsValid() || d.name.IndexOf(frag, StringComparison.OrdinalIgnoreCase) < 0) continue;
                var lvl = d.GetComponentInParent<M_Level>();
                StaticIds.TryGet(d.transform, out var id);
                sb.Append($"\n  {d.name}{id} [{(lvl != null ? lvl.name : "-")}] {(d.IsOpen() ? "open" : "CLOSED")}{(d.locked ? "+locked" : "")} at {d.transform.position} active={d.gameObject.activeInHierarchy}");
            }
            return sb.Length == 0 ? "no door matching " + frag : sb.ToString();
        }
    }
}
