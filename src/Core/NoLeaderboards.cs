using System;
using System.Reflection;
using System.Threading.Tasks;
using HarmonyLib;

namespace ClimbTogether
{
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
