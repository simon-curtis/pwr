using System.Diagnostics;
using System.Globalization;
using Pwr.Language.Syntax;
using Pwr.Language.Text;

internal static class ParserProbe
{
    public static int Run(string[] args, string defaultFixture)
    {
        var scriptPath = GetStringOption(args, "--script") ?? defaultFixture;
        var iterations = GetIntOption(args, "--iterations", 10_000);
        var warmup = GetIntOption(args, "--warmup", 100);
        var source = SourceText.FromUtf8(File.ReadAllBytes(scriptPath), scriptPath);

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
            $"Parser probe: {iterations:N0} parses, {elapsedPerParse:F3} ms/parse, {allocatedPerParse:N0} B/parse, checksum {checksum}."));
        return 0;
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
