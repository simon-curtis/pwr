using System.Diagnostics;
using System.Globalization;
using Pwr.Language.Syntax;
using Pwr.Language.Text;
using PowerShellParser = System.Management.Automation.Language.Parser;

internal static class ParserProbe
{
    public static int Run(string[] args, string defaultFixture)
    {
        var scriptPath = GetStringOption(args, "--script") ?? defaultFixture;
        var iterations = GetIntOption(args, "--iterations", 10_000);
        var warmup = GetIntOption(args, "--warmup", 100);
        var source = SourceText.FromUtf8(File.ReadAllBytes(scriptPath), scriptPath);
        var text = File.ReadAllText(scriptPath);
        var comparePowerShell = args.Contains("--compare-pwsh", StringComparer.Ordinal);

        for (var index = 0; index < warmup; index++)
        {
            using var tree = SyntaxTree.Parse(source);
            Verify(tree);
        }

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        var checksum = 0L;
        var stopwatch = Stopwatch.StartNew();
        for (var index = 0; index < iterations; index++)
        {
            using var tree = SyntaxTree.Parse(source);
            Verify(tree);
            checksum += tree.TokenCount + tree.Root.Statements.Count;
        }

        stopwatch.Stop();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
        var elapsedPerParse = stopwatch.Elapsed.TotalMilliseconds / iterations;
        var allocatedPerParse = allocated / (double)iterations;

        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"PWR parser: {iterations:N0} parses, {elapsedPerParse:F3} ms/parse, {allocatedPerParse:N0} B/parse, checksum {checksum}."));
        if (comparePowerShell)
        {
            MeasurePowerShell(text, scriptPath, warmup, iterations);
        }

        return 0;
    }

    private static void MeasurePowerShell(string text, string scriptPath, int warmup, int iterations)
    {
        for (var index = 0; index < warmup; index++)
        {
            _ = ParsePowerShell(text, scriptPath);
        }

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        var checksum = 0L;
        var stopwatch = Stopwatch.StartNew();
        for (var index = 0; index < iterations; index++)
        {
            checksum += ParsePowerShell(text, scriptPath);
        }

        stopwatch.Stop();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"pwsh parser: {iterations:N0} parses, " +
            $"{stopwatch.Elapsed.TotalMilliseconds / iterations:F3} ms/parse, " +
            $"{allocated / (double)iterations:N0} B/parse, checksum {checksum}."));
    }

    private static int ParsePowerShell(string text, string scriptPath)
    {
        var syntax = PowerShellParser.ParseInput(text, scriptPath, out var tokens, out var errors);
        if (errors.Length != 0)
        {
            throw new InvalidOperationException($"PowerShell parser produced {errors.Length} error(s).");
        }

        return syntax.Extent.EndOffset + tokens.Length;
    }

    private static void Verify(SyntaxTree tree)
    {
        if (tree.Diagnostics.Count != 0)
        {
            throw new InvalidOperationException($"Parser produced {tree.Diagnostics.Count} diagnostic(s).");
        }
    }

    private static string? GetStringOption(string[] args, string name)
    {
        var index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }

    private static int GetIntOption(string[] args, string name, int defaultValue)
    {
        var value = GetStringOption(args, name);
        return value is null ? defaultValue : int.Parse(value, CultureInfo.InvariantCulture);
    }
}
