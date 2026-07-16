using Pwr.Language;
using Pwr.Language.Semantics;
using Pwr.Language.Syntax;
using Pwr.Language.Syntax.Expressions;
using Pwr.Language.Syntax.Statements;
using Pwr.Language.Text;

namespace Pwr.LanguageServer;

public sealed record LspPosition(int Line, int Character);

public sealed record LspRange(LspPosition Start, LspPosition End);

public sealed record LspDiagnostic(LspRange Range, int Severity, string Source, string Code, string Message);

public sealed record LspHover(string Value, LspRange Range);

public sealed record LspInlayHint(LspPosition Position, string Label, int Kind);

public sealed class DocumentAnalysis(
    IReadOnlyList<LspDiagnostic> diagnostics,
    IReadOnlyList<SymbolOccurrence> occurrences,
    IReadOnlyList<LspInlayHint> inlayHints)
{
    public IReadOnlyList<LspDiagnostic> Diagnostics { get; } = diagnostics;

    public IReadOnlyList<LspInlayHint> InlayHints { get; } = inlayHints;

    public LspHover? GetHover(LspPosition position)
    {
        foreach (var occurrence in occurrences)
        {
            if (Contains(occurrence.Range, position))
            {
                return new LspHover(
                    $"```pwr\n{occurrence.Name}: {occurrence.TypeName}\n```",
                    occurrence.Range);
            }
        }

        return null;
    }

    public static DocumentAnalysis Failed(LspDiagnostic diagnostic) => new([diagnostic], [], []);

    private static bool Contains(LspRange range, LspPosition position) =>
        Compare(position, range.Start) >= 0 && Compare(position, range.End) < 0;

    private static int Compare(LspPosition left, LspPosition right)
    {
        var line = left.Line.CompareTo(right.Line);
        return line != 0 ? line : left.Character.CompareTo(right.Character);
    }
}

public static class DocumentAnalyzer
{
    public static IReadOnlyList<LspDiagnostic> Analyze(string uri, string text) =>
        AnalyzeDocument(uri, text).Diagnostics;

    public static DocumentAnalysis AnalyzeDocument(string uri, string text)
    {
        var source = SourceText.From(text, uri);
        var options = IsTypedDocument(uri) ? LanguageOptions.Typed : LanguageOptions.PowerShell;
        using var syntaxTree = SyntaxTree.Parse(source, options);
        var diagnostics = CreateDiagnostics(source, syntaxTree);
        var occurrences = new List<SymbolOccurrence>();
        var hints = new List<LspInlayHint>();
        var variables = new Dictionary<string, TypeSymbol>(StringComparer.OrdinalIgnoreCase);

        foreach (var statement in syntaxTree.Root.Statements)
        {
            switch (statement)
            {
                case LetStatementSyntax declaration:
                    _ = InferExpression(declaration.Initializer, variables, occurrences, source);
                    var declaredType = TypeSymbol.Lookup(declaration.Type.Text) ?? TypeSymbol.Any;
                    variables[declaration.Variable.Text] = declaredType;
                    occurrences.Add(CreateOccurrence(declaration.Variable, declaredType, source));
                    break;
                case AssignmentStatementSyntax assignment:
                    var assignedType = InferExpression(assignment.Expression, variables, occurrences, source);
                    if (assignedType is null)
                    {
                        variables.TryGetValue(assignment.Variable.Text, out assignedType);
                    }

                    assignedType ??= TypeSymbol.Any;
                    variables[assignment.Variable.Text] = assignedType;
                    occurrences.Add(CreateOccurrence(assignment.Variable, assignedType, source));
                    if (assignedType != TypeSymbol.Any && assignedType != TypeSymbol.Null)
                    {
                        var hintPosition = source.GetLspPosition(assignment.Variable.Span.End);
                        hints.Add(new LspInlayHint(
                            new LspPosition(hintPosition.Line, hintPosition.Column),
                            $": {assignedType.Name}",
                            Kind: 1));
                    }
                    break;
                case ExpressionStatementSyntax expression:
                    _ = InferExpression(expression.Expression, variables, occurrences, source);
                    break;
            }
        }

        return new DocumentAnalysis(diagnostics, occurrences, hints);
    }

    private static LspDiagnostic[] CreateDiagnostics(SourceText source, SyntaxTree syntaxTree)
    {
        var diagnostics = new LspDiagnostic[syntaxTree.Diagnostics.Count];
        for (var index = 0; index < diagnostics.Length; index++)
        {
            var diagnostic = syntaxTree.Diagnostics[index];
            var start = source.GetLspPosition(diagnostic.Span.Start);
            var end = source.GetLspPosition(diagnostic.Span.End);
            diagnostics[index] = new LspDiagnostic(
                new LspRange(
                    new LspPosition(start.Line, start.Column),
                    new LspPosition(end.Line, end.Column)),
                Severity: 1,
                Source: "pwr",
                Code: "PWR0001",
                diagnostic.Message);
        }

        return diagnostics;
    }

    private static TypeSymbol? InferExpression(
        ExpressionSyntax expression,
        IReadOnlyDictionary<string, TypeSymbol> variables,
        List<SymbolOccurrence> occurrences,
        SourceText source) => expression switch
        {
            LiteralExpressionSyntax literal => literal.Value switch
            {
                long => TypeSymbol.Int,
                bool => TypeSymbol.Bool,
                string => TypeSymbol.String,
                null => TypeSymbol.Null,
                _ => TypeSymbol.Any,
            },
            VariableExpressionSyntax variable => InferVariable(variable, variables, occurrences, source),
            ParenthesizedExpressionSyntax parenthesized =>
                InferExpression(parenthesized.Expression, variables, occurrences, source),
            UnaryExpressionSyntax unary => InferUnary(unary, variables, occurrences, source),
            BinaryExpressionSyntax binary => InferBinary(binary, variables, occurrences, source),
            _ => null,
        };

    private static TypeSymbol InferVariable(
        VariableExpressionSyntax expression,
        IReadOnlyDictionary<string, TypeSymbol> variables,
        List<SymbolOccurrence> occurrences,
        SourceText source)
    {
        var type = variables.TryGetValue(expression.Variable.Text, out var knownType)
            ? knownType
            : TypeSymbol.Any;
        occurrences.Add(CreateOccurrence(expression.Variable, type, source));
        return type;
    }

    private static TypeSymbol? InferUnary(
        UnaryExpressionSyntax expression,
        IReadOnlyDictionary<string, TypeSymbol> variables,
        List<SymbolOccurrence> occurrences,
        SourceText source)
    {
        var operand = InferExpression(expression.Operand, variables, occurrences, source);
        return operand == TypeSymbol.Int ? TypeSymbol.Int : null;
    }

    private static TypeSymbol? InferBinary(
        BinaryExpressionSyntax expression,
        IReadOnlyDictionary<string, TypeSymbol> variables,
        List<SymbolOccurrence> occurrences,
        SourceText source)
    {
        var left = InferExpression(expression.Left, variables, occurrences, source);
        var right = InferExpression(expression.Right, variables, occurrences, source);
        if (left == TypeSymbol.Int && right == TypeSymbol.Int)
        {
            return TypeSymbol.Int;
        }

        return left == TypeSymbol.String && right == TypeSymbol.String &&
            expression.OperatorToken.Kind == SyntaxKind.PlusToken
            ? TypeSymbol.String
            : null;
    }

    private static SymbolOccurrence CreateOccurrence(SyntaxToken token, TypeSymbol type, SourceText source)
    {
        var start = source.GetLspPosition(token.Span.Start);
        var end = source.GetLspPosition(token.Span.End);
        return new SymbolOccurrence(
            token.Text,
            type.Name,
            new LspRange(
                new LspPosition(start.Line, start.Column),
                new LspPosition(end.Line, end.Column)));
    }

    private static bool IsTypedDocument(string uri)
    {
        var path = Uri.TryCreate(uri, UriKind.Absolute, out var parsed) && parsed.IsFile
            ? parsed.LocalPath
            : uri;
        return string.Equals(Path.GetExtension(path), ".pwr", StringComparison.OrdinalIgnoreCase);
    }
}

public sealed record SymbolOccurrence(string Name, string TypeName, LspRange Range);
