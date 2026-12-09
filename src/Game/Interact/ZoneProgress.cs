using System;
using ClimbTogether.Game.World;
using ClimbTogether.Networking;
using UnityEngine;
using LevelInfo = WorldLoader.LevelInfo;

namespace ClimbTogether.Game.Interact
{
    internal static class ZoneProgress
    {
        public const float SameLevelMargin = 2f;

        public enum Verdict { Unknown, Passed, NotPassed }

        public static Verdict Passed(ushort zoneLevel, Bounds zoneBounds, NetPlayer p)
        {
            try
            {
                var wl = WorldLoader.instance;
                if (wl == null || p == null || zoneLevel == LevelSpace.NoLevel || !LevelChain.TryGetLevel(zoneLevel, out var zl) || zl == null) return Verdict.Unknown;
                var zli = LevelChain.FindLevelInfo(wl, zl);
                Streaming.RebuildMaps(wl);
                var pli = Streaming.LevelInfoOf(p);
                if (zli?.branch?.levelTracker == null || pli?.branch?.levelTracker == null) return Verdict.Unknown;

                if (pli.branch == zli.branch)
                {
                    int zi = zli.branch.levelTracker.IndexOf(zli), pi = pli.branch.levelTracker.IndexOf(pli);
                    if (zi < 0 || pi < 0) return Verdict.Unknown;
                    if (pi != zi) return pi > zi ? Verdict.Passed : Verdict.NotPassed;
                    return BeyondInLevel(zl, zoneBounds, p.Position) ? Verdict.Passed : Verdict.NotPassed;
                }
                for (var b = pli.branch; b != null; b = b.parent)
                {
                    var split = b.parentLevel;
                    if (split?.branch != zli.branch) continue;
                    int zi = zli.branch.levelTracker.IndexOf(zli), si = zli.branch.levelTracker.IndexOf(split);
                    if (zi < 0 || si < 0) return Verdict.Unknown;
                    return si > zi ? Verdict.Passed : si < zi ? Verdict.NotPassed : Verdict.Unknown;
                }
                return Verdict.Unknown;
            }
            catch (Exception e) { CtLog.Debug("[Doors] progress: " + e.Message); return Verdict.Unknown; }
        }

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
