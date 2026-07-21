using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Pwr.Language;
using Pwr.Language.Syntax;

namespace Pwr.Corpus;

internal static class CorpusRunner
{
    public static int Run(CorpusOptions options)
    {
        if (options.OutputDirectory is not null)
        {
            Directory.CreateDirectory(options.OutputDirectory);
        }

        var selectedCount = (options.Count + options.ShardCount - 1 - options.ShardIndex) / options.ShardCount;
        var hashes = new HashSet<string>(selectedCount, StringComparer.Ordinal);
        var stopwatch = Stopwatch.StartNew();
        var executed = 0;

        for (var id = options.ShardIndex; id < options.Count; id += options.ShardCount)
        {
            var testCase = CorpusGenerator.Generate(id);
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(testCase.Source)));
            if (!hashes.Add(hash))
            {
                return Fail(testCase, "generated duplicate source text");
            }

            if (options.OutputDirectory is not null)
            {
                WriteScript(options.OutputDirectory, testCase);
            }

            using (var syntaxTree = SyntaxTree.Parse(testCase.Source))
            {
                if (syntaxTree.Diagnostics.Count != 0)
                {
                    return Fail(testCase, "parser diagnostics", syntaxTree.Diagnostics.Select(diagnostic => diagnostic.Message));
                }
            }

            if (!options.ParseOnly)
            {
                using var compilation = Compilation.CreateScript(testCase.Source);
                var result = compilation.Evaluate();
                if (result.Diagnostics.Count != 0)
                {
                    return Fail(testCase, "runtime diagnostics", result.Diagnostics.Select(diagnostic => diagnostic.Message));
                }
                if (result.ErrorOutput.Count != 0)
                {
                    return Fail(testCase, "runtime error stream", result.ErrorOutput);
                }
                if (!TryConvertToInt64(result.Value, out var actual) || actual != testCase.ExpectedValue)
                {
                    return Fail(
                        testCase,
                        string.Create(CultureInfo.InvariantCulture, $"expected {testCase.ExpectedValue}, received {Format(result.Value)}"));
                }
            }

            executed++;
            if (executed % 10_000 == 0)
            {
                Console.WriteLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"Validated {executed:N0}/{selectedCount:N0} cases in {stopwatch.Elapsed.TotalSeconds:F1}s"));
            }
        }

        stopwatch.Stop();
        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"PASS: {executed:N0} unique scripts; parser=validated; runtime={(options.ParseOnly ? "skipped" : "validated")}; shard={options.ShardIndex + 1}/{options.ShardCount}; elapsed={stopwatch.Elapsed.TotalSeconds:F1}s."));
        return 0;
    }

    private static void WriteScript(string root, CorpusCase testCase)
    {
        var familyDirectory = Path.Combine(root, testCase.RuntimeShape, testCase.ExpressionFamily);
        Directory.CreateDirectory(familyDirectory);
        var path = Path.Combine(familyDirectory, $"case-{testCase.Id:D6}.ps1");
        File.WriteAllText(path, testCase.Source, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static bool TryConvertToInt64(object? value, out long result)
    {
        try
        {
            result = Convert.ToInt64(value, CultureInfo.InvariantCulture);
            return value is not null;
        }
        catch (Exception exception) when (exception is FormatException or InvalidCastException or OverflowException)
        {
            result = default;
            return false;
        }
    }

    private static int Fail(CorpusCase testCase, string reason, IEnumerable<string>? details = null)
    {
        Console.Error.WriteLine($"FAIL: corpus case {testCase.Id:D6} ({testCase.ExpressionFamily}/{testCase.RuntimeShape}): {reason}");
        if (details is not null)
        {
            foreach (var detail in details)
            {
                Console.Error.WriteLine($"  {detail}");
            }
        }
        Console.Error.WriteLine("Source:");
        Console.Error.WriteLine(testCase.Source);
        return 1;
    }

    private static string Format(object? value) => value is null
        ? "<null>"
        : $"{value} ({value.GetType().Name})";
}
