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
        var jit = MeasurePwr(script, BytecodeExecutionMode.Automatic, warmup, iterations);
        var virtualMachine = MeasurePwr(
            script, BytecodeExecutionMode.VirtualMachine, warmup, iterations);

        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Runtime fixture: numeric loop ({work:N0} iterations); warmup {warmup}; measured {iterations}."));
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"PWR CLR-JIT tier: median {jit.Median:F3} ms; P95 {jit.P95:F3} ms; {jit.BytesPerExecution:N0} B/execution; checksum {jit.Checksum}."));
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"PWR numeric bytecode VM (no codegen): median {virtualMachine.Median:F3} ms; P95 {virtualMachine.P95:F3} ms; {virtualMachine.BytesPerExecution:N0} B/execution; checksum {virtualMachine.Checksum}."));

        if (!TryMeasurePython(
            work,
            warmup,
            iterations,
            out var pythonRuntime,
            out var pythonMedian,
            out var pythonP95,
            out var pythonChecksum))
        {
            Console.WriteLine("Python was not available; no cross-runtime comparison was made.");
            return requireFaster ? 1 : 0;
        }

        var jitSpeedup = pythonMedian / jit.Median;
        var virtualMachineSpeedup = pythonMedian / virtualMachine.Median;
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{pythonRuntime}: median {pythonMedian:F3} ms; P95 {pythonP95:F3} ms; checksum {pythonChecksum}."));
        if (pythonChecksum != jit.Checksum || pythonChecksum != virtualMachine.Checksum)
        {
            Console.Error.WriteLine("The PWR VM, CLR-JIT tier, and Python produced different runtime checksums.");
            return 1;
        }
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"PWR numeric bytecode VM median speedup over Python: {virtualMachineSpeedup:F2}x."));
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"PWR CLR-JIT median speedup over Python: {jitSpeedup:F2}x."));
        if (requireFaster && virtualMachineSpeedup <= 1)
        {
            Console.Error.WriteLine("PWR's numeric bytecode VM did not beat Python on the numeric runtime fixture.");
            return 1;
        }
        return 0;
    }

    private static RuntimeMeasurement MeasurePwr(
        CompiledScript script,
        BytecodeExecutionMode executionMode,
        int warmup,
        int iterations)
    {
        var session = new EvaluationSession();
        for (var index = 0; index < warmup; index++) _ = script.Evaluate(session, executionMode);

        var samples = new double[iterations];
        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        long checksum = 0;
        for (var index = 0; index < iterations; index++)
        {
            var started = Stopwatch.GetTimestamp();
            checksum = unchecked(checksum + Convert.ToInt64(
                script.Evaluate(session, executionMode).Value,
                CultureInfo.InvariantCulture));
            samples[index] = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        }
        var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
        return new RuntimeMeasurement(
            Percentile(samples, 0.5),
            Percentile(samples, 0.95),
            allocated / iterations,
            checksum);
    }

    private static bool TryMeasurePython(
        int work,
        int warmup,
        int iterations,
        out string runtime,
        out double median,
        out double p95,
        out long checksum)
    {
        const string code = """
            import os, platform, statistics, time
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
            print(f'{platform.python_implementation()} {platform.python_version()}')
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
                runtime = string.Empty;
                median = p95 = 0;
                checksum = 0;
                return false;
            }
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            var lines = output.Trim().Split(Environment.NewLine);
            var values = lines.Length == 2 ? lines[1].Split(',') : [];
            if (process.ExitCode != 0 || values.Length != 3)
            {
                runtime = string.Empty;
                median = p95 = 0;
                checksum = 0;
                return false;
            }
            runtime = lines[0];
            median = double.Parse(values[0], CultureInfo.InvariantCulture);
            p95 = double.Parse(values[1], CultureInfo.InvariantCulture);
            checksum = long.Parse(values[2], CultureInfo.InvariantCulture);
            return true;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            runtime = string.Empty;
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

    private readonly record struct RuntimeMeasurement(
        double Median,
        double P95,
        long BytesPerExecution,
        long Checksum);
}
