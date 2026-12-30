using System;
using System.Collections.Generic;

namespace Sakura.Tests
{
    internal static class TestRunner
    {
        private static readonly List<string> Failures = new List<string>();
        public static int Passed { get; private set; }
        public static int Failed => Failures.Count;

        public static void Section(string name)
        {
            Console.WriteLine();
            Console.WriteLine("== " + name + " ==");
        }

        public static void Info(string message)
        {
            Console.WriteLine("  " + message);
        }

        public static void Check(bool condition, string message)
        {
            if (condition)
            {
                Passed++;
            }
            else
            {
                Failures.Add(message);
                Console.WriteLine("  [FAIL] " + message);
            }
        }

        public static void Equal<T>(T actual, T expected, string message)
        {
            bool ok = EqualityComparer<T>.Default.Equals(actual, expected);
            Check(ok, ok ? message : $"{message}：期望 {expected}，实际 {actual}");
        }

        public static void Close(double actual, double expected, double tolerance, string message)
        {
            bool ok = !double.IsNaN(actual) && Math.Abs(actual - expected) <= tolerance;
            Check(ok, ok ? message : $"{message}：期望 {expected:R} ± {tolerance:R}，实际 {actual:R}");
        }

        public static int Finish()
        {
            Console.WriteLine();
            Console.WriteLine($"通过 {Passed} 项，失败 {Failed} 项。");
            if (Failed > 0)
            {
                Console.WriteLine("失败列表：");
                foreach (string failure in Failures) Console.WriteLine(" - " + failure);
                return 1;
            }
            return 0;
        }
    }
}
