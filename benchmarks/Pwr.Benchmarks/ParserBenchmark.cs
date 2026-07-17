using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Running;
using Pwr.Language.Syntax;
using Pwr.Language.Text;
using PowerShellParser = System.Management.Automation.Language.Parser;

namespace Pwr.Benchmarks;

internal static class ParserBenchmarkRunner
{
    public static int Run(string[] args, string defaultFixture)
    {
        var scriptPath = GetStringOption(args, "--script") ?? defaultFixture;
        if (!File.Exists(scriptPath))
        {
            throw new FileNotFoundException("Parser benchmark fixture was not found.", scriptPath);
        }

        Environment.SetEnvironmentVariable(ParserBenchmark.ScriptEnvironmentVariable, Path.GetFullPath(scriptPath));
        var summary = BenchmarkRunner.Run<ParserBenchmark>();
        return summary.HasCriticalValidationErrors || summary.Reports.Any(static report => !report.Success) ? 1 : 0;
    }

    private static string? GetStringOption(string[] args, string name)
    {
        var index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }
}

[MemoryDiagnoser]
public class ParserBenchmark
{
    internal const string ScriptEnvironmentVariable = "PWR_BENCH_SCRIPT";

    private string _scriptPath = null!;
    private string _scriptText = null!;
    private SourceText _source = null!;

    [GlobalSetup]
    public void LoadFixture()
    {
        _scriptPath = Environment.GetEnvironmentVariable(ScriptEnvironmentVariable)
            ?? throw new InvalidOperationException($"{ScriptEnvironmentVariable} is not set.");
        var scriptBytes = File.ReadAllBytes(_scriptPath);
        _scriptText = System.Text.Encoding.UTF8.GetString(scriptBytes);
        _source = SourceText.FromUtf8(scriptBytes, _scriptPath);

        using var tree = SyntaxTree.Parse(_source);
        if (tree.Diagnostics.Count != 0)
        {
            throw new InvalidOperationException($"Parser produced {tree.Diagnostics.Count} diagnostic(s).");
        }

        _ = PowerShellParser.ParseInput(_scriptText, _scriptPath, out _, out var errors);
        if (errors.Length != 0)
        {
            throw new InvalidOperationException($"PowerShell parser produced {errors.Length} error(s).");
        }
    }

    [Benchmark(Baseline = true, Description = "PWR SyntaxTree.Parse")]
    public int ParsePwr()
    {
        using var tree = SyntaxTree.Parse(_source);
        return tree.TokenCount + tree.Root.Statements.Count;
    }

    [Benchmark(Description = "PowerShell Parser.ParseInput")]
    public int ParsePowerShell()
    {
        var syntax = PowerShellParser.ParseInput(_scriptText, _scriptPath, out var tokens, out var errors);
        return syntax.Extent.EndOffset + tokens.Length + errors.Length;
    }
}
