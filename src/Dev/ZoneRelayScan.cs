using System;
using System.Text;
using ClimbTogether.Game.Entities;
using ClimbTogether.Game.Interact;

namespace ClimbTogether.Dev
{
    internal static class ZoneRelayScan
    {
        internal static string Run(string levelFilter)
        {
            var sb = new StringBuilder();
            int relayed = 0, blocked = 0, gated = 0, mass = 0, total = 0;
            var rows = new StringBuilder();
            foreach (var lvl in LevelProbe.LevelPrefabs())
            {
                if (!string.IsNullOrEmpty(levelFilter) && lvl.name.IndexOf(levelFilter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                foreach (var tz in lvl.GetComponentsInChildren<UT_TriggerZone>(true))
                {
                    if (tz == null || !ZoneRelay.TargetsPlayers(tz.entityTags)) continue;
                    total++;
                    if (Doors.ClosesDoor(tz.onEnter) || Doors.ClosesDoor(tz.onExit)) { gated++; rows.Append($"GATED   {lvl.name} :: {tz.name}\n"); continue; }
                    bool doorOpen = ZoneRelay.OpensDoor(tz.onEnter) || ZoneRelay.OpensDoor(tz.onExit);
                    if (!doorOpen && MassScopes.ReachesMass(tz, tz.onEnter, tz.onExit)) { mass++; rows.Append($"MASS    {lvl.name} :: {tz.name}\n"); continue; }
                    bool e = ZoneRelay.Relayable(tz.onEnter, out var we), x = ZoneRelay.Relayable(tz.onExit, out var wx);
                    if ((e || x) && doorOpen && MassScopes.ReachesMass(tz, tz.onEnter, tz.onExit)) { relayed++; rows.Append($"RELAY   {lvl.name} :: {tz.name}  [mass + door open: {we ?? wx}]\n"); continue; }
                    if (e || x) { relayed++; rows.Append($"RELAY   {lvl.name} :: {tz.name}  [{(e ? "enter: " + we : "")}{(x ? " exit: " + wx : "")}]\n"); }
                    else if ((we ?? wx) != null && (we ?? wx).StartsWith("local")) { blocked++; rows.Append($"BLOCKED {lvl.name} :: {tz.name}  [{we ?? wx}]\n"); }
                }
            }
            sb.Append($"zonerelay scan '{levelFilter}': {total} player zones, {relayed} relayed, {blocked} blocked (local-only target), {gated} door-gated, {mass} mass\n");
            sb.Append(rows);
            string file = LevelProbe.OutFile("zonerelay.txt");
            System.IO.File.WriteAllText(file, sb.ToString());
            return $"{total} zones, {relayed} relayed, {blocked} blocked, {gated} gated, {mass} mass -> {file}";
        }
    }
}
