using System;

namespace ClimbTogether
{
    /// <summary>
    /// Logging facade usable from pure (Unity-free) code. The plugin points the sinks at BepInEx's logger;
    /// the test runner points them at the console.
    /// </summary>
    public static class CtLog
    {
        public static Action<string> InfoSink = Console.WriteLine;
        public static Action<string> WarnSink = s => Console.WriteLine("WARN " + s);
        public static Action<string> ErrorSink = s => Console.WriteLine("ERROR " + s);
        public static Action<string> DebugSink = s => { };

        /// <summary>Enables <see cref="Debug"/> output (config: Debug.VerboseLogging).</summary>
        public static bool Verbose;

        public static void Info(string msg) => InfoSink?.Invoke(msg);
        public static void Warn(string msg) => WarnSink?.Invoke(msg);
        public static void Error(string msg) => ErrorSink?.Invoke(msg);
        public static void Error(string msg, Exception e) => ErrorSink?.Invoke(msg + ": " + e);
        public static void Debug(string msg) { if (Verbose) DebugSink?.Invoke(msg); }
    }
}
