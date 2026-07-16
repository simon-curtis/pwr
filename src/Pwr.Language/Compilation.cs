using Pwr.Language.Binding;
using Pwr.Language.Diagnostics;
using Pwr.Language.Runtime;
using Pwr.Language.Semantics.Analysis;
using Pwr.Language.Syntax;
using Pwr.Language.Text;

namespace Pwr.Language;

public sealed class Compilation : IDisposable
{
    private Compilation(SyntaxTree syntaxTree, LanguageOptions options)
    {
        SyntaxTree = syntaxTree;
        Options = options;
    }

    public SyntaxTree SyntaxTree { get; }

    public LanguageOptions Options { get; }

    public static Compilation CreateScript(
        string text,
        LanguageOptions? options = null,
        string? filePath = null)
    {
        var effectiveOptions = options ?? LanguageOptions.PowerShell;
        return new Compilation(SyntaxTree.Parse(text, filePath, effectiveOptions), effectiveOptions);
    }

    public static Compilation CreateScript(SourceText source, LanguageOptions? options = null)
    {
        var effectiveOptions = options ?? LanguageOptions.PowerShell;
        return new Compilation(SyntaxTree.Parse(source, effectiveOptions), effectiveOptions);
    }

    public EvaluationResult Evaluate(EvaluationSession? session = null)
    {
        session ??= new EvaluationSession();
        var diagnostics = new DiagnosticBag();
        diagnostics.AddRange(SyntaxTree.Diagnostics);
        diagnostics.AddRange(SemanticAnalyzer.Analyze(SyntaxTree, Options));

        var binder = new Binder(session);
        var program = binder.Bind(SyntaxTree.Root.Statements);
        diagnostics.AddRange(program.Diagnostics);
        if (diagnostics.Count != 0)
        {
            return new EvaluationResult(null, [.. diagnostics]);
        }

        var interpreter = new Interpreter(program, session);
        return new EvaluationResult(interpreter.Evaluate(), []);
    }

    public void Dispose() => SyntaxTree.Dispose();
}
