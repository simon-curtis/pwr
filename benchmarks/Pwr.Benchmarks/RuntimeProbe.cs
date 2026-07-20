using System.Diagnostics;
using System.Globalization;
using Pwr.Language;
using Pwr.Language.Runtime;

namespace Pwr.Benchmarks;

internal static class RuntimeProbe
{
    public static int Run(string[] args)
    {
        var work = GetIntOption(args, "--work", 10_000);
        var warmup = GetIntOption(args, "--warmup", 100);
        var iterations = GetIntOption(args, "--iterations", 1_000);
        var requireFaster = args.Contains("--require-faster", StringComparer.Ordinal);
        var source = $$"""
            $result = 0
            for ($i = 0; $i -lt {{work}}; $i++) { $result += ($i * 3) - 1 }
            $result
            """;

        using var compilation = Compilation.CreateScript(source);
        var compilationResult = compilation.CompileBytecode();
        if (!compilationResult.Succeeded)
        {
            Console.Error.WriteLine(compilationResult.UnsupportedFeature ??
                string.Join(Environment.NewLine, compilationResult.Diagnostics.Select(diagnostic => diagnostic.Message)));
            return 1;
        }

        var script = compilationResult.Script!;
        var session = new EvaluationSession();
        for (var index = 0; index < warmup; index++) _ = script.Evaluate(session);
        var samples = new double[iterations];
        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        long checksum = 0;
        for (var index = 0; index < iterations; index++)
        {
            var started = Stopwatch.GetTimestamp();
            checksum = unchecked(checksum +
                Convert.ToInt64(script.Evaluate(session).Value, CultureInfo.InvariantCulture));
            samples[index] = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        }
        var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
        var pwrMedian = Percentile(samples, 0.5);
        var pwrP95 = Percentile(samples, 0.95);

        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Runtime fixture: numeric loop ({work:N0} iterations); warmup {warmup}; measured {iterations}."));
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"PWR compiled runtime: median {pwrMedian:F3} ms; P95 {pwrP95:F3} ms; {allocated / iterations:N0} B/execution; checksum {checksum}."));

        if (!TryMeasurePython(
            work, warmup, iterations, out var pythonMedian, out var pythonP95, out var pythonChecksum))
        {
            Console.WriteLine("Python was not available; no cross-runtime comparison was made.");
            return requireFaster ? 1 : 0;
        }

        var speedup = pythonMedian / pwrMedian;
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Python: median {pythonMedian:F3} ms; P95 {pythonP95:F3} ms; checksum {pythonChecksum}."));
        if (pythonChecksum != checksum)
        {
            Console.Error.WriteLine("PWR and Python produced different runtime checksums.");
            return 1;
        }
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"PWR median speedup over Python: {speedup:F2}x."));
        if (requireFaster && speedup <= 1)
        {
            Console.Error.WriteLine("PWR bytecode did not beat Python on the numeric runtime fixture.");
            return 1;
        }
        return 0;
    }

    private static bool TryMeasurePython(
        int work,
        int warmup,
        int iterations,
        out double median,
        out double p95,
        out long checksum)
    {
        const string code = """
            import os, statistics, time
            work=int(os.environ['PWR_RUNTIME_WORK']); warmup=int(os.environ['PWR_RUNTIME_WARMUP']); iterations=int(os.environ['PWR_RUNTIME_ITERATIONS'])
            def run():
                result=0
                for i in range(work): result += (i * 3) - 1
                return result
            for _ in range(warmup): run()
            samples=[]; checksum=0
            for _ in range(iterations):
                started=time.perf_counter_ns(); checksum += run(); samples.append((time.perf_counter_ns()-started)/1000000)
            samples.sort(); p95_index=min(len(samples)-1, int(len(samples)*0.95+0.999999)-1)
            print(f'{statistics.median(samples)},{samples[p95_index]},{checksum}')
            """;
        var startInfo = new ProcessStartInfo("python")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        startInfo.ArgumentList.Add("-c");
        startInfo.ArgumentList.Add(code);
        startInfo.Environment["PWR_RUNTIME_WORK"] = work.ToString(CultureInfo.InvariantCulture);
        startInfo.Environment["PWR_RUNTIME_WARMUP"] = warmup.ToString(CultureInfo.InvariantCulture);
        startInfo.Environment["PWR_RUNTIME_ITERATIONS"] = iterations.ToString(CultureInfo.InvariantCulture);
        try
        {
            using var process = Process.Start(startInfo);
            if (process is null)
            {
                median = p95 = 0;
                checksum = 0;
                return false;
            }
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            var values = output.Trim().Split(',');
            if (process.ExitCode != 0 || values.Length < 3)
            {
                median = p95 = 0;
                checksum = 0;
                return false;
            }
            median = double.Parse(values[0], CultureInfo.InvariantCulture);
            p95 = double.Parse(values[1], CultureInfo.InvariantCulture);
            checksum = long.Parse(values[2], CultureInfo.InvariantCulture);
            return true;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            median = p95 = 0;
            checksum = 0;
            return false;
        }
    }

    private static double Percentile(double[] samples, double percentile)
    {
        var sorted = samples.Order().ToArray();
        var index = Math.Min(sorted.Length - 1, (int)Math.Ceiling(sorted.Length * percentile) - 1);
        if (percentile == 0.5 && sorted.Length % 2 == 0)
        {
            return (sorted[sorted.Length / 2 - 1] + sorted[sorted.Length / 2]) / 2;
        }
        return sorted[index];
    }

    private static int GetIntOption(string[] args, string name, int fallback)
    {
        var index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length
            ? int.Parse(args[index + 1], CultureInfo.InvariantCulture)
            : fallback;
    }
}
