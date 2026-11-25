using System;
using System.Reflection;
using System.Threading.Tasks;
using HarmonyLib;

namespace ClimbTogether
{
    /// <summary>
    /// Runs played with ClimbTogether installed (single player included, and every test run) are never submitted to
    /// the Steam leaderboards. The upload itself (the only LeaderboardApi implementation,
    /// SteamManager.SteamLeaderboardApi.PlaceScore) is skipped unconditionally; the rest of the run end is the game's.
    /// If that anchor can't be patched, the game's own switch (WK_Leaderboard_Core.disableLeaderboards) is used instead.
    /// Applied first and on its own, before any other patch, so it can't be lost to another patch's failure.
    /// The in-session guards in World/ProgressionGuards stay as a second layer.
    /// </summary>
    internal static class NoLeaderboards
    {
        internal static bool UploadPatched { get; private set; }

        internal static void Apply(Harmony harmony)
        {
            try
            {
                Type steamApi = AccessTools.Inner(typeof(SteamManager), "SteamLeaderboardApi");
                MethodInfo place = steamApi != null ? AccessTools.Method(steamApi, "PlaceScore") : null;
                if (place == null) throw new MissingMethodException("SteamManager+SteamLeaderboardApi.PlaceScore");
                harmony.Patch(place, prefix: new HarmonyMethod(typeof(NoLeaderboards), nameof(SkipUpload)));
                UploadPatched = true;
                CtLog.Info("Leaderboards: score uploads are disabled while ClimbTogether is installed.");
            }
            catch (Exception e)
            {
                SwitchOff("upload patch failed (" + e.Message + ")");
            }
        }

        /// <summary>Uses the game's own kill switch (also skips the win bonus, so it's only the fallback).</summary>
        private static void SwitchOff(string why)
        {
            try
            {
                CL_Leaderboard.WK_Leaderboard_Core.disableLeaderboards = true;
                CtLog.Warn("Leaderboards: " + why + "; leaderboards switched off via the game's setting instead.");
            }
            catch (Exception e)
            {
                CtLog.Error("Leaderboards: could not disable leaderboards at all — do not play ranked runs with this build", e);
            }
        }

        private static bool SkipUpload(ref Task<(bool scoreChanged, Task detailsUploadFinished)> __result)
        {
            CtLog.Info("Leaderboards: score upload skipped (ClimbTogether installed).");
            __result = Task.FromResult((false, Task.CompletedTask));
            return false;
        }
    }
}
