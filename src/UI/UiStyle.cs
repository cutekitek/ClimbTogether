using UnityEngine;

namespace ClimbTogether.UI
{
    internal static class UiStyle
    {
        public static string Sanitize(string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            var sb = new System.Text.StringBuilder(Mathf.Min(s.Length, max));
            foreach (char ch in s)
            {
                if (sb.Length >= max) break;
                if (char.IsControl(ch)) continue;
                sb.Append(ch);
            }
            return sb.ToString().Trim();
        }
    }
}
