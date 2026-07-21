using System.Globalization;

namespace Pwr.Corpus;

internal sealed record CorpusOptions(
    int Count,
    int ShardIndex,
    int ShardCount,
    string? OutputDirectory,
    bool ParseOnly)
{
    public static CorpusOptions Parse(string[] args)
    {
        var count = CorpusGenerator.FullCorpusSize;
        var shardIndex = 0;
        var shardCount = 1;
        string? outputDirectory = null;
        var parseOnly = false;

        for (var index = 0; index < args.Length; index++)
        {
            switch (args[index])
            {
                case "--count": count = ParseInt(Next(args, ref index), "--count"); break;
                case "--shard-index": shardIndex = ParseInt(Next(args, ref index), "--shard-index"); break;
                case "--shard-count": shardCount = ParseInt(Next(args, ref index), "--shard-count"); break;
                case "--output": outputDirectory = Path.GetFullPath(Next(args, ref index)); break;
                case "--parse-only": parseOnly = true; break;
                case "--help": PrintHelp(); Environment.Exit(0); break;
                default: throw new ArgumentException($"Unknown argument '{args[index]}'. Use --help for usage.");
            }
        }

        if (count is < 1 or > CorpusGenerator.FullCorpusSize)
        {
            throw new ArgumentOutOfRangeException(nameof(args), count, $"Count must be between 1 and {CorpusGenerator.FullCorpusSize}.");
        }
        if (shardCount < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(args), shardCount, "Shard count must be positive.");
        }
        if (shardIndex < 0 || shardIndex >= shardCount)
        {
            throw new ArgumentOutOfRangeException(nameof(args), shardIndex, "Shard index must be within the shard count.");
        }

        return new CorpusOptions(count, shardIndex, shardCount, outputDirectory, parseOnly);
    }

    private static int ParseInt(string value, string option) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : throw new ArgumentException($"{option} requires an integer, but received '{value}'.");

    private static string Next(string[] args, ref int index) =>
        ++index < args.Length
            ? args[index]
            : throw new ArgumentException($"Missing value for {args[index - 1]}.");

    private static void PrintHelp() => Console.WriteLine(
        """
        PWR deterministic parser/runtime corpus

        Usage:
          dotnet run --project tests/Pwr.Corpus -c Release -- [options]

        Options:
          --count N          Run the first N cases (default: 100000).
          --parse-only       Parse cases without evaluating them.
          --shard-count N    Split the selected cases into N stable shards.
          --shard-index N    Run zero-based shard N (default: 0).
          --output PATH      Also write selected cases as .ps1 files.
          --help             Show this help.
        """);
}
