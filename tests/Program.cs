using System;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace Terrarium3D.Tests;

internal static class Program
{
    public static string ModRoot
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "build.txt")))
                dir = dir.Parent;
            return dir?.FullName ?? throw new Exception("build.txt not found above the test binary");
        }
    }

    // No arguments: every check. Otherwise the named ones; "bench" means bench-*.
    private static int Main(string[] args)
    {
        static bool Matches(string arg, string name)
            => arg == name || (arg == "bench" && name.StartsWith("bench-"));
        var chosen = Checks.All.Where(c => args.Length == 0 || args.Any(a => Matches(a, c.Name))).ToList();
        if (args.Any(a => !Checks.All.Any(c => Matches(a, c.Name))))
        {
            Console.WriteLine("checks: " + string.Join(", ", Checks.All.Select(c => c.Name)) + ", bench");
            return 2;
        }
        int failed = 0;
        foreach (var (name, run) in chosen)
        {
            var clock = Stopwatch.StartNew();
            try
            {
                run();
                Console.WriteLine($"PASS {name} ({clock.Elapsed.TotalSeconds:F1}s)");
            }
            catch (Exception e)
            {
                failed++;
                Console.WriteLine($"FAIL {name}: {(e.InnerException ?? e).Message}");
                if (Environment.GetEnvironmentVariable("TEST_TRACE") != null) Console.WriteLine(e);
            }
        }
        Console.WriteLine($"{chosen.Count - failed}/{chosen.Count} passed");
        return failed == 0 ? 0 : 1;
    }
}
