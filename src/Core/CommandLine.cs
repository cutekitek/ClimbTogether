using System;

namespace ClimbTogether
{
    public static class CommandLine
    {
        private static string[] _args;

        public static string[] Args => _args ?? (_args = Environment.GetCommandLineArgs());

        public static bool Has(string flag) => Array.Exists(Args, a => string.Equals(a, flag, StringComparison.OrdinalIgnoreCase));

        public static string ValueAfter(string flag)
        {
            var args = Args;
            string value = null;
            for (int i = 0; i + 1 < args.Length; i++)
                if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase)) value = args[i + 1];
            return value;
        }
    }
}
