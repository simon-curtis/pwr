using System.Diagnostics;
using System.Globalization;
using Pwr.Benchmarks;

const string defaultFixture = @"D:\git\cma\main\Technical\SourceCode\Databases\CMA_ODS\Development Scripts - will not be deployed\ARM Data Comparison\00 - Rebuild-And-Load.ps1";

if (args.Contains("--benchmark-parser", StringComparer.Ordinal))
{
    return ParserBenchmarkRunner.Run(args, defaultFixture);
}

if (args.Contains("--profile-parser", StringComparer.Ordinal))
{
    return ParserProbe.Run(args, defaultFixture);
}

if (args.Contains("--profile-analysis", StringComparer.Ordinal))
{
    return AnalysisProbe.Run(args, defaultFixture);
}

if (args.Contains("--profile-runtime", StringComparer.Ordinal))
{
    return RuntimeProbe.Run(args);
}

if (args.Contains("--profile-pipeline", StringComparer.Ordinal))
{
    return PipelineProbe.Run(args);
}

if (args.Contains("--profile-provider", StringComparer.Ordinal))
{
    return ProviderProbe.Run(args);
}

var options = Options.Parse(args, defaultFixture);
if (!File.Exists(options.ScriptPath))
{
    return Fail($"Fixture not found: {options.ScriptPath}");
}

if (!File.Exists(options.PwrPath))
{
    return Fail($"PWR apphost not found: {options.PwrPath}\nBuild it first with: dotnet build Pwr.slnx -c Release");
}

var pwsh = CreatePwshStartInfo(options.ScriptPath);
var pwr = CreatePwrStartInfo(options.PwrPath, options.ScriptPath);

Console.WriteLine($"Fixture: {options.ScriptPath}");
Console.WriteLine($"Warmup: {options.Warmup}; measured iterations: {options.Iterations}");
Console.WriteLine("Both commands parse only; neither executes the script.");

for (var index = 0; index < options.Warmup; index++)
{
    _ = Measure(pwsh);
    _ = Measure(pwr);
}

var pwshSamples = new double[options.Iterations];
var pwrSamples = new double[options.Iterations];
for (var index = 0; index < options.Iterations; index++)
{
    // Alternate order to reduce systematic temperature and scheduling bias.
    if ((index & 1) == 0)
    {
        pwshSamples[index] = Measure(pwsh);
        pwrSamples[index] = Measure(pwr);
    }
    else
    {
        pwrSamples[index] = Measure(pwr);
        pwshSamples[index] = Measure(pwsh);
    }
}

var pwshStats = Statistics.From(pwshSamples);
var pwrStats = Statistics.From(pwrSamples);
var ratio = pwshStats.Median / pwrStats.Median;

Console.WriteLine();
Console.WriteLine("Engine     Median       P95       Min      Mean");
Print("pwsh", pwshStats);
Print("pwr", pwrStats);
Console.WriteLine();
Console.WriteLine($"PWR median speedup: {ratio:F2}x");

if (options.RequireFaster && ratio <= 1.0)
{
    return Fail("PWR did not beat pwsh median parse/startup latency.");
}

return 0;

static ProcessStartInfo CreatePwshStartInfo(string scriptPath)
{
    const string command = "$t=$null;$e=$null;[System.Management.Automation.Language.Parser]::ParseFile($env:PWR_BENCH_SCRIPT,[ref]$t,[ref]$e)|Out-Null;if($e.Count){exit 1}";
    var info = BaseStartInfo("pwsh");
    info.ArgumentList.Add("-NoLogo");
    info.ArgumentList.Add("-NoProfile");
    info.ArgumentList.Add("-NonInteractive");
    info.ArgumentList.Add("-Command");
    info.ArgumentList.Add(command);
    info.Environment["PWR_BENCH_SCRIPT"] = scriptPath;
    return info;
}

static ProcessStartInfo CreatePwrStartInfo(string pwrPath, string scriptPath)
{
    var info = BaseStartInfo(pwrPath);
    info.ArgumentList.Add("--parse-only");
    info.ArgumentList.Add(scriptPath);
    return info;
}

static ProcessStartInfo BaseStartInfo(string fileName) => new(fileName)
{
    UseShellExecute = false,
    CreateNoWindow = true,
    RedirectStandardOutput = true,
    RedirectStandardError = true,
};

static double Measure(ProcessStartInfo startInfo)
{
    var stopwatch = Stopwatch.StartNew();
    using var process = Process.Start(startInfo) ?? throw new InvalidOperationException($"Could not start {startInfo.FileName}.");
    var output = process.StandardOutput.ReadToEndAsync();
    var error = process.StandardError.ReadToEndAsync();
    process.WaitForExit();
    Task.WaitAll(output, error);
    stopwatch.Stop();

    if (process.ExitCode != 0)
    {
        throw new InvalidOperationException(
            $"{startInfo.FileName} exited with {process.ExitCode}: {error.Result}{output.Result}");
    }

    return stopwatch.Elapsed.TotalMilliseconds;
}

static void Print(string name, Statistics statistics) => Console.WriteLine(string.Create(
    CultureInfo.InvariantCulture,
    $"{name,-8} {statistics.Median,8:F2}ms {statistics.P95,8:F2}ms {statistics.Minimum,8:F2}ms {statistics.Mean,8:F2}ms"));

static int Fail(string message)
{
    Console.Error.WriteLine(message);
    return 1;
}

internal sealed record Options(string ScriptPath, string PwrPath, int Warmup, int Iterations, bool RequireFaster)
{
    public static Options Parse(string[] args, string defaultScript)
    {
        var root = FindRepositoryRoot();
        var appHostName = OperatingSystem.IsWindows() ? "pwr.exe" : "pwr";
        var script = defaultScript;
        var pwr = Path.Combine(root, "src", "Pwr.Cli", "bin", "Release", "net10.0", appHostName);
        var warmup = 3;
        var iterations = 20;
        var requireFaster = false;

        for (var index = 0; index < args.Length; index++)
        {
            switch (args[index])
            {
                case "--script": script = NextValue(args, ref index); break;
                case "--pwr": pwr = Path.GetFullPath(NextValue(args, ref index)); break;
                case "--warmup": warmup = int.Parse(NextValue(args, ref index), CultureInfo.InvariantCulture); break;
                case "--iterations": iterations = int.Parse(NextValue(args, ref index), CultureInfo.InvariantCulture); break;
                case "--require-faster": requireFaster = true; break;
                default: throw new ArgumentException($"Unknown argument: {args[index]}");
            }
        }

        return new Options(Path.GetFullPath(script), pwr, warmup, iterations, requireFaster);
    }

    private static string NextValue(string[] args, ref int index)
    {
        if (++index >= args.Length)
        {
            throw new ArgumentException("Missing argument value.");
        }

        return args[index];
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(Environment.CurrentDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Pwr.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? Environment.CurrentDirectory;
    }
}

internal readonly record struct Statistics(double Median, double P95, double Minimum, double Mean)
{
    public static Statistics From(double[] samples)
    {
        var sorted = samples.Order().ToArray();
        var middle = sorted.Length / 2;
        var median = sorted.Length % 2 == 0
            ? (sorted[middle - 1] + sorted[middle]) / 2
            : sorted[middle];
        var p95Index = Math.Min(sorted.Length - 1, (int)Math.Ceiling(sorted.Length * 0.95) - 1);
        return new Statistics(median, sorted[p95Index], sorted[0], sorted.Average());
    }
}
