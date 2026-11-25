using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.Game.World
{
    /// <summary>
    /// Pause in a session only shows the pause menu: no Time.timeScale = 0, no isPaused, no AudioListener.pause.
    /// <para>Time scale policy while Net.Active (RefreshTimescale):</para>
    /// <list type="bullet">
    /// <item>start gate holding → 0 (everyone starts together);</item>
    /// <item>run ended (vanilla game-over / win sequence, runHasEnded) → vanilla (end-screen slow motion is local and the
    /// shared simulation is over anyway);</item>
    /// <item>host → 1 always: the host simulates the world for everybody, so console timescale, the player's slow-time
    /// buff and hit-stop (FreezeForTime is skipped on the host) are ignored;</item>
    /// <item>client → only the short hit-stop (tempTimeScaleMult) is kept: it is local feedback lasting ~0.1 s and the
    /// client only renders host-driven puppets, so nobody else is affected.</item>
    /// </list>
    /// Vanilla behaviour is untouched when not in a session.
    /// </summary>
    public static class WorldPause
    {
        /// <summary>True while this machine shows the pause menu in a session (game input should be blocked: WS-H).</summary>
        public static bool MenuOpen { get; internal set; }
        internal static int LastUnpauseFrame = -1;
    }

    [HarmonyPatch(typeof(CL_GameManager), nameof(CL_GameManager.Pause))]
    internal static class Patch_CL_GameManager_Pause
    {
        private static bool Prefix(CL_GameManager __instance)
        {
            if (!Net.Active) return true;
            if (Time.frameCount == WorldPause.LastUnpauseFrame) return false; // the key that closed the menu
            if (WorldPause.MenuOpen) { __instance.UnPause(); return false; } // pause key toggles
            Cursor.lockState = CursorLockMode.None;
            GameAccess.SetShowCursor(true);
            if (__instance.pauseMenu != null) __instance.pauseMenu.SetActive(true);
            WorldPause.MenuOpen = true;
            return false;
        }
    }

    [HarmonyPatch(typeof(CL_GameManager), nameof(CL_GameManager.UnPause))]
    internal static class Patch_CL_GameManager_UnPause
    {
        private static bool Prefix(CL_GameManager __instance)
        {
            if (!Net.Active) return true;
            if (!CL_GameManager.isDead())
            {
                Cursor.lockState = CursorLockMode.Locked;
                GameAccess.SetShowCursor(false);
            }
            if (__instance.pauseMenu != null) __instance.pauseMenu.SetActive(false);
            AudioListener.pause = false;
            CommandConsole.HideConsole();
            WorldPause.MenuOpen = false;
            WorldPause.LastUnpauseFrame = Time.frameCount;
            return false;
        }
    }

    [HarmonyPatch(typeof(CL_GameManager), nameof(CL_GameManager.RefreshTimescale))]
    internal static class Patch_CL_GameManager_RefreshTimescale
    {
        private static bool Prefix()
        {
            if (!Net.Active || CL_GameManager.runHasEnded) return true;
            float ts;
            if (StartGate.Holding) ts = 0f;
            else if (Net.IsHost) ts = 1f;
            else ts = Mathf.Clamp01(GameAccess.TempTimeScaleMult);
            Time.timeScale = ts;
            GameAccess.SetPlayerPerceivedTimeScale(1f);
            return false;
        }
    }

    /// <summary>Hit-stop would freeze the host's simulation for everyone: skipped on the host, kept local on clients.</summary>
    [HarmonyPatch(typeof(CL_GameManager), nameof(CL_GameManager.FreezeForTime))]
    internal static class Patch_CL_GameManager_FreezeForTime
    {
        private static bool Prefix() => !Net.IsHost;
    }
}
