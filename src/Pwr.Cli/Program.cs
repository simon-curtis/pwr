using System.Globalization;
using System.Text;
using Pwr.Language;
using Pwr.Language.Diagnostics;
using Pwr.Language.Linting;
using Pwr.Language.Runtime;
using Pwr.Language.Syntax;
using Pwr.Language.Text;

return Run(args);

static int Run(string[] args)
{
    if (args is ["--help" or "-h"])
    {
        PrintHelp();
        return 0;
    }

    var typed = args.Contains("--typed", StringComparer.Ordinal);
    var parseOnly = args.Contains("--parse-only", StringComparer.Ordinal);
    var lint = args.Contains("--lint", StringComparer.Ordinal);
    var filteredArgs = args
        .Where(argument => argument is not ("--typed" or "--parse-only" or "--lint"))
        .ToArray();

    if (filteredArgs.Length == 0 && !lint)
    {
        return RunRepl(typed ? LanguageOptions.Typed : LanguageOptions.PowerShell);
    }

    SourceText source;
    string? path = null;
    if (filteredArgs is ["-c" or "--command", var command])
    {
        source = SourceText.From(command);
    }
    else if (filteredArgs is [var filePath])
    {
        path = Path.IsPathFullyQualified(filePath) ? filePath : Path.GetFullPath(filePath);
        if (!File.Exists(path))
        {
            Console.Error.WriteLine($"pwr: file not found: {path}");
            return 2;
        }

        source = SourceText.FromUtf8(File.ReadAllBytes(path), path);
        typed |= string.Equals(Path.GetExtension(path), ".pwr", StringComparison.OrdinalIgnoreCase);
    }
    else
    {
        Console.Error.WriteLine("pwr: invalid arguments. Use --help for usage.");
        return 2;
    }

    var options = typed ? LanguageOptions.Typed : LanguageOptions.PowerShell;
    if (lint)
    {
        return Lint(source, options);
    }
    if (parseOnly)
    {
        return Parse(source, options);
    }

    return Evaluate(source, options, new EvaluationSession());
}

static int Lint(SourceText source, LanguageOptions options)
{
    using var compilation = Compilation.CreateScript(source, options);
    var semanticModel = compilation.GetSemanticModel();
    var compilerDiagnostics = compilation.GetDiagnostics(semanticModel);
    foreach (var diagnostic in compilerDiagnostics)
    {
        PrintDiagnostic(source, diagnostic);
    }

    var lintDiagnostics = Linter.Analyze(compilation, semanticModel);
    foreach (var diagnostic in lintDiagnostics)
    {
        PrintLintDiagnostic(source, diagnostic);
    }

    return compilerDiagnostics.Count == 0 && lintDiagnostics.Count == 0 ? 0 : 1;
}

static int Parse(SourceText source, LanguageOptions options)
{
    using var syntaxTree = SyntaxTree.Parse(source, options);
    foreach (var diagnostic in syntaxTree.Diagnostics)
    {
        PrintDiagnostic(syntaxTree.Text, diagnostic);
    }

    if (syntaxTree.Diagnostics.Count != 0)
    {
        return 1;
    }

#if !RELEASE
    Console.WriteLine($"Parsed {syntaxTree.Text.Length} UTF-8 bytes and {syntaxTree.TokenCount} tokens in {syntaxTree.Root.Statements.Count} top-level statement(s).");
#endif
    return 0;
}

static int RunRepl(LanguageOptions options)
{
    var session = new EvaluationSession();
    var submission = new StringBuilder();
    while (true)
    {
        Console.Write(submission.Length == 0 ? "pwr> " : ">> ");
        var line = Console.ReadLine();
        if (line is null)
        {
            if (submission.Length != 0)
            {
                Evaluate(SourceText.From(submission.ToString()), options, session);
            }
            return 0;
        }

        if (submission.Length != 0) submission.AppendLine();
        submission.Append(line);
        var source = SourceText.From(submission.ToString());
        if (!Compilation.IsCompleteSubmission(source, options)) continue;

        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler cancelHandler = (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            cancellation.Cancel();
        };
        Console.CancelKeyPress += cancelHandler;
        session.CancellationToken = cancellation.Token;
        try
        {
            Evaluate(source, options, session);
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine("^C");
        }
        finally
        {
            session.CancellationToken = CancellationToken.None;
            Console.CancelKeyPress -= cancelHandler;
        }
        submission.Clear();
    }
}

static int Evaluate(SourceText source, LanguageOptions options, EvaluationSession session)
{
    using var compilation = Compilation.CreateScript(source, options);
    var result = compilation.Evaluate(session);
    if (!result.Succeeded)
    {
        foreach (var diagnostic in result.Diagnostics)
        {
            PrintDiagnostic(compilation.SyntaxTree.Text, diagnostic);
        }

        return 1;
    }

    foreach (var value in result.Output)
    {
        if (value is not null) WriteOutput(value);
    }
    foreach (var error in result.ErrorOutput)
    {
        Console.Error.WriteLine(error);
    }

    return 0;
}

static void WriteOutput(object value)
{
    if (value is System.Collections.IEnumerable values and not string and not System.Collections.IDictionary)
    {
        foreach (var item in values)
        {
            if (item is not null) WriteOutput(item);
        }
        return;
    }
    Console.WriteLine(Convert.ToString(value, CultureInfo.InvariantCulture));
}

static void PrintDiagnostic(SourceText source, Diagnostic diagnostic)
{
    var position = source.GetLinePosition(diagnostic.Span.Start);

    var location = source.FilePath is null
        ? $"({position.Line},{position.Column})"
        : $"{source.FilePath}({position.Line},{position.Column})";
    Console.Error.WriteLine($"{location}: error PWR0001: {diagnostic.Message}");
}

static void PrintLintDiagnostic(SourceText source, LintDiagnostic diagnostic)
{
    var position = source.GetLinePosition(diagnostic.Span.Start);
    var location = source.FilePath is null
        ? $"({position.Line},{position.Column})"
        : $"{source.FilePath}({position.Line},{position.Column})";
    Console.Error.WriteLine($"{location}: warning {diagnostic.Id}: {diagnostic.Message}");
}

static void PrintHelp()
{
    Console.WriteLine("""
        PWR - PowerShell compatibility, without the wait.

        Usage:
          pwr                         Start the REPL
          pwr [-c|--command] <text>   Evaluate a command
          pwr <file.ps1|file.pwr>     Evaluate a script

        Options:
          --typed                    Enable typed PWR extensions
          --parse-only               Parse and validate without executing
          --lint                     Check without executing; fail on errors or lint warnings
          -h, --help                 Show help

        Files ending in .pwr enable typed mode automatically.
        """);
}
