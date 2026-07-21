using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using Pwr.Language;
using Pwr.Language.Runtime;
using Pwr.Language.Semantics;

namespace Pwr.Benchmarks;

internal static class PipelineProbe
{
    public static int Run(string[] args)
    {
        var records = ReadInt(args, "--records", 1_000);
        var warmup = ReadInt(args, "--warmup", 3);
        var iterations = ReadInt(args, "--iterations", 20);
        var maximumStages = ReadInt(args, "--stages", 8);
        var capacity = ReadInt(args, "--capacity", 32);
        var stageCounts = new[] { 1, 4, maximumStages }.Distinct().Order().ToArray();

        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Pipeline probe: {records:N0} records; capacity {capacity}; warmup {warmup}; measured {iterations}."));
        var workloads = new[]
        {
            PipelineWorkload.Synchronous,
            PipelineWorkload.Cheap,
            PipelineWorkload.Conversion,
            PipelineWorkload.Native,
        };
        var workloadName = ReadString(args, "--workload");
        if (workloadName is not null)
        {
            if (!Enum.TryParse<PipelineWorkload>(workloadName, ignoreCase: true, out var selected))
            {
                throw new ArgumentException($"Unknown pipeline workload '{workloadName}'.");
            }
            workloads = [selected];
        }
        foreach (var workload in workloads)
        {
            foreach (var stages in stageCounts)
            {
                var result = Measure(workload, stages, records, capacity, warmup, iterations);
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"{workload,-10} {stages,2} stage(s): median {result.Latency.Median:F3} ms; " +
                    $"P95 {result.Latency.P95:F3} ms; {result.Throughput:N0} records/s; " +
                    $"peak buffer {result.PeakBuffer}; {result.AllocatedBytes:N0} B/execution."));
            }
        }
        return 0;
    }

    private static PipelineProbeResult Measure(
        PipelineWorkload workload,
        int stages,
        int records,
        int capacity,
        int warmup,
        int iterations)
    {
        for (var index = 0; index < warmup; index++) _ = Execute(workload, stages, records, capacity);
        var samples = new double[iterations];
        long allocated = 0;
        var peakBuffer = 0;
        for (var index = 0; index < iterations; index++)
        {
            var before = GC.GetTotalAllocatedBytes(precise: true);
            var stopwatch = Stopwatch.StartNew();
            var metrics = Execute(workload, stages, records, capacity);
            stopwatch.Stop();
            samples[index] = stopwatch.Elapsed.TotalMilliseconds;
            allocated += GC.GetTotalAllocatedBytes(precise: true) - before;
            peakBuffer = Math.Max(peakBuffer, metrics.MaximumBufferedRecords);
        }
        var latency = Statistics.From(samples);
        return new PipelineProbeResult(
            latency,
            records / (latency.Median / 1000d),
            peakBuffer,
            allocated / iterations);
    }

    private static PipelineExecutionMetrics Execute(
        PipelineWorkload workload,
        int stages,
        int records,
        int capacity)
    {
        var session = new EvaluationSession { PipelineCapacity = capacity };
        if (workload == PipelineWorkload.Synchronous)
        {
            session.RegisterCommand("Get-Sync", _ => new CommandResult(
                Enumerable.Range(0, records).Select(index => (object?)(long)index), []));
            session.RegisterCommand(
                "Copy-Sync",
                context => CommandResult.FromOutput(context.BoundParameters["$Value"]),
                parameters:
                [
                    new CommandParameter("Value", TypeSymbol.Int, ValueFromPipeline: true),
                ]);
        }
        else
        {
            session.RegisterAsyncCommand("Get-Records", context => ValueTask.FromResult(
                AsyncCommandResult.FromOutput(Generate(records, workload == PipelineWorkload.Conversion,
                    context.CancellationToken))));
            session.RegisterAsyncCommand(
                "Copy-Record",
                context => ValueTask.FromResult(AsyncCommandResult.FromOutput(
                    context.BoundParameters["$Value"])),
                parameters:
                [
                    new CommandParameter("Value", TypeSymbol.Int, ValueFromPipeline: true),
                ]);
        }

        var sourceCommand = workload == PipelineWorkload.Synchronous ? "Get-Sync" : "Get-Records";
        var stage = workload switch
        {
            PipelineWorkload.Synchronous => "Copy-Sync",
            PipelineWorkload.Native => "pwsh -NoLogo -NoProfile -NonInteractive -Command '$input'",
            _ => "Copy-Record",
        };
        var source = sourceCommand + string.Concat(Enumerable.Repeat($" | {stage}", stages));
        var result = Compilation.CreateScript(source).Evaluate(session);
        if (result.Diagnostics.Count != 0 || result.Output.Count != records)
        {
            throw new InvalidOperationException(
                $"Pipeline probe failed for {workload}/{stages}: " +
                $"{string.Join("; ", result.Diagnostics.Select(diagnostic => diagnostic.Message))}");
        }
        return session.LastPipelineMetrics ?? new PipelineExecutionMetrics(
            capacity, stages, MaximumBufferedRecords: 0, LiveStages: 0, WasCanceled: false, Stages: []);
    }

    private static async IAsyncEnumerable<object?> Generate(
        int records,
        bool strings,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        for (var index = 0; index < records; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return strings
                ? index.ToString(CultureInfo.InvariantCulture)
                : (long)index;
            await Task.Yield();
        }
    }

    private static int ReadInt(string[] args, string option, int fallback)
    {
        var index = Array.IndexOf(args, option);
        if (index < 0) return fallback;
        if (++index >= args.Length) throw new ArgumentException($"Missing value for {option}.");
        return int.Parse(args[index], CultureInfo.InvariantCulture);
    }

    private static string? ReadString(string[] args, string option)
    {
        var index = Array.IndexOf(args, option);
        if (index < 0) return null;
        if (++index >= args.Length) throw new ArgumentException($"Missing value for {option}.");
        return args[index];
    }

    private enum PipelineWorkload
    {
        Synchronous,
        Cheap,
        Conversion,
        Native,
    }

    private sealed record PipelineProbeResult(
        Statistics Latency,
        double Throughput,
        int PeakBuffer,
        long AllocatedBytes);
}
