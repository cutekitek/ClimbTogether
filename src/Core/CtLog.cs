using System;

namespace ClimbTogether
{
    public static class CtLog
    {
        public static Action<string> InfoSink = Console.WriteLine;
        public static Action<string> WarnSink = s => Console.WriteLine("WARN " + s);
        public static Action<string> ErrorSink = s => Console.WriteLine("ERROR " + s);
        public static Action<string> DebugSink = s => { };

        public static bool Verbose;

        public static void Info(string msg) => InfoSink?.Invoke(msg);
        public static void Warn(string msg) => WarnSink?.Invoke(msg);
        public static void Error(string msg) => ErrorSink?.Invoke(msg);
        public static void Error(string msg, Exception e) => ErrorSink?.Invoke(msg + ": " + e);
        public static void Debug(string msg) { if (Verbose) DebugSink?.Invoke(msg); }
    }
}
