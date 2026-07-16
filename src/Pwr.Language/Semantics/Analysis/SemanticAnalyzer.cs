using Pwr.Language.Diagnostics;
using Pwr.Language.Syntax;
using Pwr.Language.Syntax.Statements;

namespace Pwr.Language.Semantics.Analysis;

/// <summary>
/// Runs syntax-level semantic rules before name and type binding. Keeping this pass
/// separate gives future flow analysis and compatibility checks a stable home.
/// </summary>
internal static class SemanticAnalyzer
{
    public static IReadOnlyList<Diagnostic> Analyze(SyntaxTree syntaxTree, LanguageOptions options)
    {
        var diagnostics = new DiagnosticBag();
        foreach (var statement in syntaxTree.Root.Statements)
        {
            if (statement is LetStatementSyntax let && options.Mode != LanguageMode.TypedPwr)
            {
                diagnostics.Report(let.LetKeyword.Span, "'let' declarations require typed PWR mode.");
            }
        }

        return [.. diagnostics];
    }
}
