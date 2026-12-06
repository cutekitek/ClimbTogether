using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace ClimbTogether.Dev
{
    internal static class DevArgs
    {
        internal static float F(string[] parts, int i, float def) =>
            parts.Length > i && float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : def;

        internal static string Short(string s, int limit, string ellipsis) =>
            s == null ? "" : (s.Length > limit ? s.Substring(0, limit) + ellipsis : s).Replace("\n", "\n");

        internal static string PathFrom(Transform t, Transform root, string empty = ".")
        {
            var parts = new List<string>();
            for (var x = t; x != null && x != root; x = x.parent) parts.Add(x.name);
            parts.Reverse();
            return parts.Count == 0 ? empty : string.Join("/", parts);
        }

        internal static string PathPlain(Transform t, Transform root) => PathFrom(t, root, "");
    }
}
