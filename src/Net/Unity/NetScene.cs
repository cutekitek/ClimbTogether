using UnityEngine.SceneManagement;

namespace ClimbTogether.Networking
{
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
