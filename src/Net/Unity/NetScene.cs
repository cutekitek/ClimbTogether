using UnityEngine.SceneManagement;

namespace ClimbTogether.Networking
{
    /// <summary>Which scene kinds carry replicated gameplay. Menus/boot scenes never replicate spawns or state.</summary>
    public static class NetScene
    {
        public static bool IsGameplay
        {
            get
            {
                string n = SceneManager.GetActiveScene().name;
                return n != "Main-Menu" && n != "Intro" && n != "PlatformInit" && !string.IsNullOrEmpty(n);
            }
        }
    }
}
