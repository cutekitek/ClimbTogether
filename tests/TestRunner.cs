using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace ClimbTogether.Tests
{
    /// <summary>Marks a public static void method as a test.</summary>
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class TestAttribute : Attribute { }

    public static class Assert
    {
        public static void True(bool c, string msg = "expected true") { if (!c) throw new Exception(msg); }
        public static void Equal<T>(T expected, T actual, string msg = null)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
                throw new Exception($"{msg ?? "not equal"}: expected <{expected}> got <{actual}>");
        }
        public static void Near(float expected, float actual, float eps, string msg = null)
        {
            if (Math.Abs(expected - actual) > eps) throw new Exception($"{msg ?? "not near"}: expected {expected}±{eps} got {actual}");
        }
    }

    public static class Program
    {
        public static int Main(string[] args)
        {
            string filter = args.Length > 0 ? args[0] : null;
            var tests = typeof(Program).Assembly.GetTypes()
                .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static))
                .Where(m => m.GetCustomAttribute<TestAttribute>() != null)
                .Where(m => filter == null || (m.DeclaringType.Name + "." + m.Name).Contains(filter))
                .OrderBy(m => m.DeclaringType.Name).ThenBy(m => m.Name).ToList();
            int failed = 0;
            foreach (var t in tests)
            {
                string name = t.DeclaringType.Name + "." + t.Name;
                try { t.Invoke(null, null); Console.WriteLine("PASS " + name); }
                catch (TargetInvocationException e) { failed++; Console.WriteLine("FAIL " + name + ": " + e.InnerException); }
            }
            Console.WriteLine($"{tests.Count - failed}/{tests.Count} passed");
            return failed == 0 ? 0 : 1;
        }
    }
}
