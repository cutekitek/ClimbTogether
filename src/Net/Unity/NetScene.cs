using UnityEngine.SceneManagement;

namespace ClimbTogether.Networking
{
    public static class NetScene
    {
        public const string Menu = "Main-Menu";
        public const string GameMain = "Game-Main";
        public const string MenuGamemode = "GM_MainMenu";

        public static bool InMenu => SceneManager.GetActiveScene().name == Menu;

        public static bool IsGameplay
        {
            get
            {
                string n = SceneManager.GetActiveScene().name;
                return n != Menu && n != "Intro" && n != "PlatformInit" && !string.IsNullOrEmpty(n);
            }
        }
    }
}
