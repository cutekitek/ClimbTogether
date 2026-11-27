using System;
using System.IO;
using HarmonyLib;

namespace ClimbTogether.Dev
{
    /// <summary>
    /// Dev flag <c>-ct-save-dir DIR</c>: the game's save folder (ShipmatesIO.PersistentDataPath: wk_save.json, Sessions/,
    /// Backups/) becomes DIR, so test instances never touch the real profile. On first use the real wk_save.json is
    /// copied into DIR (read-only on the original) so the test starts from realistic data. Inert without the flag.
    /// </summary>
    internal static class SaveDirRedirect
    {
        private static bool _parsed;
        private static string _dir;

        internal static string Dir
        {
            get
            {
                if (_parsed) return _dir;
                _parsed = true;
                var args = Environment.GetCommandLineArgs();
                string name = null;
                for (int i = 0; i + 1 < args.Length; i++)
                {
                    if (string.Equals(args[i], "-ct-save-dir", StringComparison.OrdinalIgnoreCase)) _dir = args[i + 1];
                    if (string.Equals(args[i], "-ct-name", StringComparison.OrdinalIgnoreCase)) name = args[i + 1];
                }
                if (_dir == null) return null;
                if (!string.IsNullOrEmpty(name)) _dir = Path.Combine(_dir, name); // launch-two: one folder per instance
                try
                {
                    Directory.CreateDirectory(_dir);
                    string real = UnityEngine.Application.persistentDataPath;
                    foreach (var f in new[] { "wk_save.json" })
                    {
                        string src = Path.Combine(real, f), dst = Path.Combine(_dir, f);
                        if (File.Exists(src) && !File.Exists(dst)) File.Copy(src, dst);
                    }
                    CtLog.Info($"[Dev] save folder redirected to {_dir} (real: {real})");
                }
                catch (Exception e) { CtLog.Warn("[Dev] save folder redirect: " + e.Message); }
                return _dir;
            }
        }
    }

    [HarmonyPatch(typeof(ShipmatesIO), nameof(ShipmatesIO.PersistentDataPath), MethodType.Getter)]
    internal static class Patch_ShipmatesIO_PersistentDataPath
    {
        private static bool Prefix(ref string __result)
        {
            var d = SaveDirRedirect.Dir;
            if (d == null) return true;
            __result = d;
            return false;
        }
    }
}
