using System.Diagnostics;
using System.Globalization;
using Pwr.LanguageServer;

internal static class AnalysisProbe
{
    public static int Run(string[] args, string defaultFixture)
    {
        var scriptPath = Path.GetFullPath(GetStringOption(args, "--script") ?? defaultFixture);
        var iterations = GetIntOption(args, "--iterations", 1_000);
        var warmup = GetIntOption(args, "--warmup", 20);
        var maximumAllocatedBytes = GetLongOption(args, "--max-allocated-bytes");
        var text = File.ReadAllText(scriptPath);
        var uri = new Uri(scriptPath).AbsoluteUri;
        var sample = DocumentAnalyzer.AnalyzeDocument(uri, text);
        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"Fixture: {scriptPath} ({new FileInfo(scriptPath).Length:N0} bytes); " +
            $"{sample.Diagnostics.Count:N0} diagnostic(s), {sample.InlayHints.Count:N0} hint(s)."));
        for (var index = 0; index < warmup; index++)
        {
            _ = Analyze(uri, text);
        }

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        var checksum = 0L;
        var stopwatch = Stopwatch.StartNew();
        for (var index = 0; index < iterations; index++)
        {
            checksum += Analyze(uri, text);
        }

        stopwatch.Stop();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
        var allocatedPerAnalysis = allocated / (double)iterations;
        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"Analysis probe: {iterations:N0} analyses, " +
            $"{stopwatch.Elapsed.TotalMilliseconds / iterations:F3} ms/analysis, " +
            $"{allocatedPerAnalysis:N0} B/analysis, checksum {checksum}."));
        if (maximumAllocatedBytes is not null && allocatedPerAnalysis > maximumAllocatedBytes.Value)
        {
            Console.Error.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"Analysis allocation limit exceeded: {allocatedPerAnalysis:N0} > " +
                $"{maximumAllocatedBytes.Value:N0} B/analysis."));
            return 1;
        }

        return 0;
    }

    private static int Analyze(string uri, string text)
    {
        var analysis = DocumentAnalyzer.AnalyzeDocument(uri, text);
        return analysis.Diagnostics.Count + analysis.InlayHints.Count;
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

    private static long? GetLongOption(string[] args, string name)
    {
        var value = GetStringOption(args, name);
        return value is null ? null : long.Parse(value, CultureInfo.InvariantCulture);
    }
}
