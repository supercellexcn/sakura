using System;
using System.IO;

namespace Sakura.Tests
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            string goldenDir = Environment.GetEnvironmentVariable("SAKURA_GOLDEN_DIR");
            for (int i = 0; i < args.Length - 1; i++)
                if (args[i] == "--golden") goldenDir = args[i + 1];
            if (string.IsNullOrWhiteSpace(goldenDir))
            {
                string root = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", ".."));
                goldenDir = Path.Combine(root, "tests", "golden");
            }
            Console.WriteLine("golden: " + goldenDir);

            bool imageOnly = false, jsonOnly = false, p1Only = false, p2Only = false, p3Only = false, p4Only = false, p5Only = false, noUi = false;
            foreach (string arg in args)
            {
                if (arg == "--image") imageOnly = true;
                else if (arg == "--json") jsonOnly = true;
                else if (arg == "--p1") p1Only = true;
                else if (arg == "--p2") p2Only = true;
                else if (arg == "--p3") p3Only = true;
                else if (arg == "--p4") p4Only = true;
                else if (arg == "--p5") p5Only = true;
                else if (arg == "--no-ui") noUi = true;
            }
            bool runAll = !imageOnly && !jsonOnly && !p1Only && !p2Only && !p3Only && !p4Only && !p5Only;

            string tempRoot = Path.Combine(Path.GetTempPath(), "sakura-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRoot);
            try
            {
                if (runAll || jsonOnly) JsonTests.Run();
                if (runAll || p1Only)
                {
                    P1Tests.RunTheme(goldenDir);
                    P1Tests.RunConfig(tempRoot);
                    P1Tests.RunServices(tempRoot);
                }
                if (runAll || imageOnly) ImageGoldenTests.Run(goldenDir);
                if (runAll || p2Only) P2Tests.Run(goldenDir, tempRoot);
                if (runAll || p3Only) P3Tests.Run(goldenDir, tempRoot);
                if (runAll || p4Only) P4Tests.Run(goldenDir, tempRoot);
                if (runAll || p5Only) P5Tests.Run(goldenDir, tempRoot);
                if ((runAll || p1Only) && !noUi) P1Tests.RunUi(tempRoot);
            }
            catch (Exception ex)
            {
                Console.WriteLine("[FATAL] " + ex);
                TestRunner.Check(false, "未捕获异常：" + ex.GetType().Name + ": " + ex.Message);
            }
            finally
            {
                try { Directory.Delete(tempRoot, recursive: true); } catch { }
            }
            return TestRunner.Finish();
        }
    }
}
