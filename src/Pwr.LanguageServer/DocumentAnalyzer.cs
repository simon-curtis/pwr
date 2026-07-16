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
                if (occurrence.Kind is not null)
                {
                    return new LspHover(
                        $"```powershell\n{occurrence.Signature}\n```\n\n" +
                        $"**{occurrence.Kind}** · `{occurrence.Module}`\n\n" +
                        $"Returns: `{occurrence.TypeName}`\n\n{occurrence.Description}",
                        occurrence.Range);
                }

                return new LspHover(
                    occurrence.Description is null
                        ? $"```pwr\n{occurrence.Name}: {occurrence.TypeName}\n```"
                        : $"```pwr\n{occurrence.Name}: {occurrence.TypeName}\n```\n\n{occurrence.Description}",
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

        AddAutomaticVariableOccurrences(source, occurrences);
        AddBuiltInCommandOccurrences(source, occurrences);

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
            CommandExpressionSyntax command => InferCommand(command, variables, occurrences, source),
            MemberAccessExpressionSyntax member => InferMemberAccess(member, variables, occurrences, source),
            _ => null,
        };

    private static TypeSymbol InferVariable(
        VariableExpressionSyntax expression,
        IReadOnlyDictionary<string, TypeSymbol> variables,
        List<SymbolOccurrence> occurrences,
        SourceText source)
    {
        if (variables.TryGetValue(expression.Variable.Text, out var knownType))
        {
            occurrences.Add(CreateOccurrence(expression.Variable, knownType, source));
            return knownType;
        }

        if (AutomaticVariableCatalog.TryGet(expression.Variable.Text, out var automaticVariable))
        {
            occurrences.Add(CreateOccurrence(expression.Variable, automaticVariable, source));
            return automaticVariable.InferenceType;
        }

        occurrences.Add(CreateOccurrence(expression.Variable, TypeSymbol.Any, source));
        return TypeSymbol.Any;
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

    private static TypeSymbol InferCommand(
        CommandExpressionSyntax expression,
        IReadOnlyDictionary<string, TypeSymbol> variables,
        List<SymbolOccurrence> occurrences,
        SourceText source)
    {
        foreach (var argument in expression.Arguments)
        {
            _ = InferExpression(argument, variables, occurrences, source);
        }

        return BuiltInCommandCatalog.TryGet(expression.Command.Text, out var command)
            ? command.InferenceType
            : TypeSymbol.Any;
    }

    private static TypeSymbol InferMemberAccess(
        MemberAccessExpressionSyntax expression,
        IReadOnlyDictionary<string, TypeSymbol> variables,
        List<SymbolOccurrence> occurrences,
        SourceText source)
    {
        _ = InferExpression(expression.Expression, variables, occurrences, source);
        var receiverType = GetExpressionDisplayType(expression.Expression);
        var member = expression.Member.Text;
        if (receiverType is not null && BuiltInMemberCatalog.TryGet(receiverType, member, out var definition))
        {
            occurrences.Add(CreateMemberOccurrence(expression, definition, source));
            return definition.InferenceType;
        }

        return (receiverType, member.ToLowerInvariant()) switch
        {
            ("PathInfo", "path" or "providerpath") => TypeSymbol.String,
            ("FileInfo" or "DirectoryInfo", "name" or "fullname" or "extension") => TypeSymbol.String,
            (_, "count" or "length") => TypeSymbol.Int,
            _ => TypeSymbol.Any,
        };
    }

    private static string? GetExpressionDisplayType(ExpressionSyntax expression) => expression switch
    {
        ParenthesizedExpressionSyntax parenthesized => GetExpressionDisplayType(parenthesized.Expression),
        CommandExpressionSyntax command when BuiltInCommandCatalog.TryGet(command.Command.Text, out var definition) =>
            definition.OutputType,
        MemberAccessExpressionSyntax member => member.Member.Text.ToLowerInvariant() switch
        {
            "path" or "providerpath" or "name" or "fullname" or "extension" => "string",
            "count" or "length" => "int",
            _ => "object",
        },
        _ => null,
    };

    private static SymbolOccurrence CreateMemberOccurrence(
        MemberAccessExpressionSyntax expression,
        BuiltInMemberDefinition definition,
        SourceText source)
    {
        var span = TextSpan.FromBounds(expression.DotToken.Span.Start, expression.Member.Span.End);
        var start = source.GetLspPosition(span.Start);
        var end = source.GetLspPosition(span.End);
        return new SymbolOccurrence(
            string.Concat(".", expression.Member.Text),
            definition.DisplayType,
            new LspRange(
                new LspPosition(start.Line, start.Column),
                new LspPosition(end.Line, end.Column)),
            definition.Description,
            "Property",
            definition.ReceiverType,
            definition.Signature);
    }

    private static SymbolOccurrence CreateOccurrence(SyntaxToken token, TypeSymbol type, SourceText source)
        => CreateOccurrence(token.Text, token.Span, type.Name, description: null, source);

    private static SymbolOccurrence CreateOccurrence(
        SyntaxToken token,
        AutomaticVariableDefinition definition,
        SourceText source) =>
        CreateOccurrence(token.Text, token.Span, definition.DisplayType, definition.Description, source);

    private static SymbolOccurrence CreateOccurrence(
        string name,
        TextSpan span,
        string typeName,
        string? description,
        SourceText source)
    {
        var start = source.GetLspPosition(span.Start);
        var end = source.GetLspPosition(span.End);
        return new SymbolOccurrence(
            name,
            typeName,
            new LspRange(
                new LspPosition(start.Line, start.Column),
                new LspPosition(end.Line, end.Column)),
            description);
    }

    private static void AddAutomaticVariableOccurrences(
        SourceText source,
        List<SymbolOccurrence> occurrences)
    {
        var knownStarts = occurrences.Select(occurrence => occurrence.Range.Start).ToHashSet();
        var parsedOccurrences = occurrences
            .OrderBy(occurrence => occurrence.Range.Start.Line)
            .ThenBy(occurrence => occurrence.Range.Start.Character)
            .ToArray();
        var latestOccurrences = new Dictionary<string, SymbolOccurrence>(StringComparer.OrdinalIgnoreCase);
        var parsedOccurrenceIndex = 0;
        var text = source.AsUtf8Span();
        var inSingleQuotedString = false;
        var inDoubleQuotedString = false;
        var inLineComment = false;
        var inBlockComment = false;

        for (var position = 0; position < text.Length; position++)
        {
            var current = text[position];
            var next = position + 1 < text.Length ? text[position + 1] : (byte)0;
            if (inLineComment)
            {
                if (current is (byte)'\r' or (byte)'\n')
                {
                    inLineComment = false;
                }
                continue;
            }

            if (inBlockComment)
            {
                if (current == (byte)'#' && next == (byte)'>')
                {
                    inBlockComment = false;
                    position++;
                }
                continue;
            }

            if (!inSingleQuotedString && current == (byte)'`' && inDoubleQuotedString)
            {
                position++;
                continue;
            }

            if (!inDoubleQuotedString && current == (byte)'\'')
            {
                if (inSingleQuotedString && next == (byte)'\'')
                {
                    position++;
                }
                else
                {
                    inSingleQuotedString = !inSingleQuotedString;
                }
                continue;
            }

            if (!inSingleQuotedString && current == (byte)'"')
            {
                inDoubleQuotedString = !inDoubleQuotedString;
                continue;
            }

            if (inSingleQuotedString)
            {
                continue;
            }

            if (!inDoubleQuotedString && current == (byte)'<' && next == (byte)'#')
            {
                inBlockComment = true;
                position++;
                continue;
            }

            if (!inDoubleQuotedString && current == (byte)'#')
            {
                inLineComment = true;
                continue;
            }

            if (current != (byte)'$')
            {
                continue;
            }

            var span = ScanVariable(text, position);
            if (span.Length <= 1)
            {
                continue;
            }

            var name = NormalizeVariableName(source.GetText(span));
            if (!AutomaticVariableCatalog.TryGet(name, out var definition))
            {
                continue;
            }

            var start = source.GetLspPosition(span.Start);
            var startPosition = new LspPosition(start.Line, start.Column);
            while (parsedOccurrenceIndex < parsedOccurrences.Length &&
                ComparePositions(parsedOccurrences[parsedOccurrenceIndex].Range.Start, startPosition) <= 0)
            {
                var parsedOccurrence = parsedOccurrences[parsedOccurrenceIndex++];
                latestOccurrences[NormalizeVariableName(parsedOccurrence.Name)] = parsedOccurrence;
            }

            if (knownStarts.Add(startPosition))
            {
                latestOccurrences.TryGetValue(name, out var priorOccurrence);
                var occurrence = CreateOccurrence(
                    source.GetText(span),
                    span,
                    priorOccurrence?.TypeName ?? definition.DisplayType,
                    priorOccurrence is null ? definition.Description : priorOccurrence.Description,
                    source);
                occurrences.Add(occurrence);
                latestOccurrences[name] = occurrence;
            }

            position = span.End - 1;
        }
    }

    private static TextSpan ScanVariable(ReadOnlySpan<byte> text, int start)
    {
        var position = start + 1;
        if (position < text.Length && text[position] == (byte)'{')
        {
            position++;
            while (position < text.Length && text[position] != (byte)'}')
            {
                position++;
            }
            if (position < text.Length)
            {
                position++;
            }
            return TextSpan.FromBounds(start, position);
        }

        while (position < text.Length && IsVariableNamePart(text[position]))
        {
            position++;
        }
        return TextSpan.FromBounds(start, position);
    }

    private static bool IsVariableNamePart(byte value) =>
        value is (byte)'_' or (byte)'?' or (byte)'$' or (byte)'^' ||
        value is >= (byte)'a' and <= (byte)'z' or >= (byte)'A' and <= (byte)'Z' or >= (byte)'0' and <= (byte)'9';

    private static string NormalizeVariableName(string name) =>
        name.Length >= 4 && name[1] == '{' && name[^1] == '}'
            ? string.Concat("$", name.AsSpan(2, name.Length - 3))
            : name;

    private static int ComparePositions(LspPosition left, LspPosition right)
    {
        var line = left.Line.CompareTo(right.Line);
        return line != 0 ? line : left.Character.CompareTo(right.Character);
    }

    private static void AddBuiltInCommandOccurrences(
        SourceText source,
        List<SymbolOccurrence> occurrences)
    {
        var text = source.AsUtf8Span();
        var expectsCommand = true;
        var inSingleQuotedString = false;
        var inDoubleQuotedString = false;
        var inLineComment = false;
        var inBlockComment = false;

        for (var position = 0; position < text.Length; position++)
        {
            var current = text[position];
            var next = position + 1 < text.Length ? text[position + 1] : (byte)0;
            if (inLineComment)
            {
                if (current is (byte)'\r' or (byte)'\n')
                {
                    inLineComment = false;
                    expectsCommand = true;
                }
                continue;
            }

            if (inBlockComment)
            {
                if (current == (byte)'#' && next == (byte)'>')
                {
                    inBlockComment = false;
                    position++;
                }
                continue;
            }

            if (inSingleQuotedString)
            {
                if (current == (byte)'\'' && next == (byte)'\'')
                {
                    position++;
                }
                else if (current == (byte)'\'')
                {
                    inSingleQuotedString = false;
                }
                continue;
            }

            if (inDoubleQuotedString)
            {
                if (current == (byte)'`')
                {
                    position++;
                }
                else if (current == (byte)'"')
                {
                    inDoubleQuotedString = false;
                }
                continue;
            }

            if (current == (byte)'<' && next == (byte)'#')
            {
                inBlockComment = true;
                position++;
                continue;
            }

            if (current == (byte)'#')
            {
                inLineComment = true;
                continue;
            }

            if (current == (byte)'\'')
            {
                inSingleQuotedString = true;
                expectsCommand = false;
                continue;
            }

            if (current == (byte)'"')
            {
                inDoubleQuotedString = true;
                expectsCommand = false;
                continue;
            }

            if (current is (byte)'\r' or (byte)'\n' or (byte)';' or (byte)'|' or (byte)'{' or (byte)'(' or (byte)'=')
            {
                expectsCommand = true;
                continue;
            }

            if (current is (byte)'}' or (byte)')')
            {
                expectsCommand = false;
                continue;
            }

            if (current is (byte)' ' or (byte)'\t' or (byte)'`')
            {
                continue;
            }

            if (current == (byte)'&')
            {
                expectsCommand = true;
                continue;
            }

            if (expectsCommand && current is (byte)'?' or (byte)'%')
            {
                var aliasName = ((char)current).ToString();
                if (BuiltInCommandCatalog.TryGet(aliasName, out var alias))
                {
                    occurrences.Add(CreateCommandOccurrence(
                        aliasName,
                        new TextSpan(position, 1),
                        alias,
                        source));
                }

                expectsCommand = false;
                continue;
            }

            if (current == (byte)'$')
            {
                var variable = ScanVariable(text, position);
                position = Math.Max(position, variable.End - 1);
                expectsCommand = false;
                continue;
            }

            if (!IsCommandNameStart(current))
            {
                continue;
            }

            var start = position;
            while (position + 1 < text.Length && IsCommandNamePart(text[position + 1]))
            {
                position++;
            }

            var span = TextSpan.FromBounds(start, position + 1);
            var token = source.GetText(span);
            var unqualifiedName = token[(token.LastIndexOf('\\') + 1)..];
            if (expectsCommand && BuiltInCommandCatalog.TryGet(unqualifiedName, out var command))
            {
                occurrences.Add(CreateCommandOccurrence(token, span, command, source));
            }

            expectsCommand = string.Equals(token, "return", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(token, "throw", StringComparison.OrdinalIgnoreCase);
        }
    }

    private static SymbolOccurrence CreateCommandOccurrence(
        string name,
        TextSpan span,
        BuiltInCommandDefinition command,
        SourceText source)
    {
        var start = source.GetLspPosition(span.Start);
        var end = source.GetLspPosition(span.End);
        return new SymbolOccurrence(
            name,
            command.OutputType,
            new LspRange(
                new LspPosition(start.Line, start.Column),
                new LspPosition(end.Line, end.Column)),
            command.Synopsis,
            command.Kind,
            command.Module,
            command.Syntax);
    }

    private static bool IsCommandNameStart(byte value) =>
        value is (byte)'_' or >= (byte)'a' and <= (byte)'z' or >= (byte)'A' and <= (byte)'Z';

    private static bool IsCommandNamePart(byte value) =>
        IsCommandNameStart(value) || value is (byte)'-' or (byte)'.' or (byte)'\\' or
        >= (byte)'0' and <= (byte)'9';

    private static bool IsTypedDocument(string uri)
    {
        var path = Uri.TryCreate(uri, UriKind.Absolute, out var parsed) && parsed.IsFile
            ? parsed.LocalPath
            : uri;
        return string.Equals(Path.GetExtension(path), ".pwr", StringComparison.OrdinalIgnoreCase);
    }
}

public sealed record SymbolOccurrence(
    string Name,
    string TypeName,
    LspRange Range,
    string? Description,
    string? Kind = null,
    string? Module = null,
    string? Signature = null);
