using System.Diagnostics;
using System.Globalization;
using Pwr.Language.Runtime;

namespace Pwr.Benchmarks;

internal static class ProviderProbe
{
    public static int Run(string[] args)
    {
        var iterations = Option(args, "--iterations", 100);
        var warmup = Option(args, "--warmup", 10);
        var records = Option(args, "--records", 1000);
        var root = Path.Combine(Path.GetTempPath(), "pwr-provider-benchmark-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            for (var index = 0; index < records; index++)
                File.WriteAllText(Path.Combine(root, $"item{index:D6}.txt"), "value");
            File.WriteAllLines(Path.Combine(root, "content.dat"), Enumerable.Repeat("provider record", records));
            var providers = new EvaluationSession().Providers;
            providers.NewDrive("Bench", "FileSystem", root);
            Console.WriteLine($"Provider fixture: {records} files plus a {records}-line content file; warmup {warmup}; iterations {iterations}.");
            Measure("enumerate first 10", () => providers.EnumerateChildren("Bench:/").Take(10).Count());
            Measure("content first 10", () => providers.EnumerateContent("Bench:/content.dat").Take(10).Count());
            Measure("enumerate all", () => providers.EnumerateChildren("Bench:/").Count());
            Measure("wildcard resolution", () => providers.ResolvePaths("Bench:/item*.txt").Count);
            return 0;

            void Measure(string name, Func<int> operation)
            {
                for (var index = 0; index < warmup; index++) _ = operation();
                var samples = new double[iterations];
                long checksum = 0;
                var before = GC.GetAllocatedBytesForCurrentThread();
                for (var index = 0; index < iterations; index++)
                {
                    var start = Stopwatch.GetTimestamp();
                    checksum += operation();
                    samples[index] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                }
                var allocated = (GC.GetAllocatedBytesForCurrentThread() - before) / (double)iterations;
                Array.Sort(samples);
                var median = (samples[(iterations - 1) / 2] + samples[iterations / 2]) / 2;
                var p95 = samples[(int)Math.Ceiling(iterations * 0.95) - 1];
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"{name}: median {median:F3} ms; P95 {p95:F3} ms; {allocated:F0} B/operation; checksum {checksum}."));
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static int Option(string[] args, string name, int fallback)
    {
        var index = Array.IndexOf(args, name);
        if (index < 0) return fallback;
        if (index + 1 >= args.Length || !int.TryParse(args[index + 1], CultureInfo.InvariantCulture, out var value) || value < 1)
            throw new ArgumentException($"{name} requires a positive integer.");
        return value;
    }
}
