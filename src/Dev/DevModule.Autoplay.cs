using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Text;
using ClimbTogether.Networking;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ClimbTogether.Dev
{
    public sealed partial class DevModule
    {
        private void TryAutoplay()
        {
            if (Net.Active && !Net.IsHost) { _autoplayDone = true; return; }
            if (Net.Active && Net.PlayerCount < _waitPeers) return;
            if (!Net.Active && _waitPeers > 1) return;
            bool levels = _autoplay.StartsWith("levels:", StringComparison.OrdinalIgnoreCase);
            var gm = FindGamemode(levels ? "GM_Level_Tester" : _autoplay);
            if (gm == null) return;
            if (levels && AccessTools.Field(typeof(CL_GameManager), "gamemodeArgs")?.GetValue(null) is System.Collections.Generic.List<string> gmArgs)
            {
                gmArgs.Clear();
                gmArgs.AddRange(_autoplay.Substring(7).Split(',').Select(s => s.Trim()).Where(s => s.Length > 0));
                CtLog.Info("[Dev] autoplay: level tester playlist " + string.Join(",", gmArgs));
            }
            _autoplayDone = true;
            CtLog.Info($"[Dev] autoplay: starting gamemode '{gm.gamemodeName}' ({gm.name}) scene {gm.gamemodeScene}");
            CL_GameManager.gamemode = gm;
            SceneManager.LoadScene(gm.gamemodeScene);
        }

        private static bool _listed;

        private static M_Gamemode FindGamemode(string name)
        {
            M_Gamemode first = null, campaign = null;
            var names = new StringBuilder();
            foreach (var gm in GameAssets.Gamemodes())
            {
                names.Append(gm.gamemodeName).Append('/').Append(gm.name).Append("; ");
                if (!string.IsNullOrEmpty(name) && (gm.gamemodeName == name || gm.name == name)) return gm;
                if (first == null) first = gm;
                if (gm.name == "GM_Campaign") campaign = gm;
            }
            if (!_listed && names.Length > 0) { _listed = true; CtLog.Info("[Dev] gamemodes: " + names); }
            if (string.IsNullOrEmpty(name)) return campaign ?? first;
            return null;
        }
    }
}
