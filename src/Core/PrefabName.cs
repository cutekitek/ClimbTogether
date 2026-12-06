using System;

namespace ClimbTogether
{
    public static class PrefabName
    {
        public static string Of(string instanceName)
        {
            if (string.IsNullOrEmpty(instanceName)) return "";
            int i = instanceName.IndexOf("(Clone)", StringComparison.Ordinal);
            return (i >= 0 ? instanceName.Substring(0, i) : instanceName).Trim();
        }
    }
}
