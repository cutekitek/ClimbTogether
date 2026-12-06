namespace ClimbTogether.Game.Interact
{
    internal static class TipText
    {
        public static void Show(string text)
        {
            try { CL_UIManager.instance?.tipHeader?.ShowText(text); } catch { }
        }
    }
}
