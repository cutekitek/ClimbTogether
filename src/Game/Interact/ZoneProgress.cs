using System;
using ClimbTogether.Game.World;
using ClimbTogether.Networking;
using UnityEngine;
using LevelInfo = WorldLoader.LevelInfo;

namespace ClimbTogether.Game.Interact
{
    /// <summary>
    /// "Is this player already past that gated zone?" for players who never touched it (they took another way, climbed
    /// around it, or were somewhere the host could not see them enter).
    /// <para>0.3.4 counted any player 20 m above the zone top as past it. That assumes the route only climbs. The Endless
    /// Abyss route runs sideways for ~1.3 km at a fixed height (entrances at y -58.75) and then climbs 61 m through its
    /// outro into the break room, whose door-closing "New Trigger" sits around y 4..24: a teammate standing high on a
    /// garden / transit structure behind counted as "past" it, so the break room door closed in front of them.</para>
    /// <para>Now the level chain decides: a player in a later level of the zone's branch (or in a branch split off after
    /// the zone's level) has passed it; one in an earlier level has not; in the zone's own level the player must be
    /// beyond the zone's far side along the level's entrance → exit direction. Only when the levels are unknown (not
    /// indexed / no level info) does the old height rule apply.</para>
    /// </summary>
    internal static class ZoneProgress
    {
        /// <summary>Same-level rule: the player must be this far beyond the zone's far side (entrance → exit axis).</summary>
        public const float SameLevelMargin = 2f;

        public enum Verdict { Unknown, Passed, NotPassed }

        public static Verdict Passed(ushort zoneLevel, Bounds zoneBounds, NetPlayer p)
        {
            try
            {
                var wl = WorldLoader.instance;
                if (wl == null || p == null || zoneLevel == LevelSpace.NoLevel || !LevelChain.TryGetLevel(zoneLevel, out var zl) || zl == null) return Verdict.Unknown;
                var zli = LevelChain.FindLevelInfo(wl, zl);
                var pli = Streaming.LevelInfoOf(p);
                if (zli?.branch?.levelTracker == null || pli?.branch?.levelTracker == null) return Verdict.Unknown;

                if (pli.branch == zli.branch)
                {
                    int zi = zli.branch.levelTracker.IndexOf(zli), pi = pli.branch.levelTracker.IndexOf(pli);
                    if (zi < 0 || pi < 0) return Verdict.Unknown;
                    if (pi != zi) return pi > zi ? Verdict.Passed : Verdict.NotPassed;
                    return BeyondInLevel(zl, zoneBounds, p.Position) ? Verdict.Passed : Verdict.NotPassed;
                }
                // the player's branch split off the zone's branch: compare the split level with the zone's level
                for (var b = pli.branch; b != null; b = b.parent)
                {
                    var split = b.parentLevel;
                    if (split?.branch != zli.branch) continue;
                    int zi = zli.branch.levelTracker.IndexOf(zli), si = zli.branch.levelTracker.IndexOf(split);
                    if (zi < 0 || si < 0) return Verdict.Unknown;
                    return si > zi ? Verdict.Passed : si < zi ? Verdict.NotPassed : Verdict.Unknown;   // same level: unknown order
                }
                // the zone is in a branch the player is not in and did not come from: the player took another way
                // (main path vs. side branch); their position says nothing about this zone
                return Verdict.Unknown;
            }
            catch (Exception e) { CtLog.Debug("[Doors] progress: " + e.Message); return Verdict.Unknown; }
        }

        /// <summary>In the zone's level: is the point beyond the zone's far side along entrance → exit?</summary>
        private static bool BeyondInLevel(M_Level lvl, Bounds zone, Vector3 point)
        {
            var en = lvl.GetLevelEntrance();
            var ex = lvl.GetLevelExit();
            if (en == null || ex == null) return false;
            var dir = ex.position - en.position;
            if (dir.sqrMagnitude < 1f) return false;
            dir.Normalize();
            float far = float.NegativeInfinity;
            var c = zone.center; var e = zone.extents;
            for (int i = 0; i < 8; i++)
            {
                var corner = c + new Vector3((i & 1) != 0 ? e.x : -e.x, (i & 2) != 0 ? e.y : -e.y, (i & 4) != 0 ? e.z : -e.z);
                far = Mathf.Max(far, Vector3.Dot(corner - en.position, dir));
            }
            return Vector3.Dot(point - en.position, dir) > far + SameLevelMargin;
        }
    }
}
