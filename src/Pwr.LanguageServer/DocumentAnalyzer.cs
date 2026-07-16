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

public sealed record LspLocation(string Uri, LspRange Range);

public sealed class DocumentAnalysis(
    IReadOnlyList<LspDiagnostic> diagnostics,
    IReadOnlyList<SymbolOccurrence> occurrences,
    IReadOnlyList<LspInlayHint> inlayHints)
{
    public IReadOnlyList<LspDiagnostic> Diagnostics { get; } = diagnostics;

    public IReadOnlyList<LspInlayHint> InlayHints { get; } = inlayHints;

    public LspLocation? GetDefinition(LspPosition position, string uri)
    {
        foreach (var occurrence in occurrences)
        {
            if (occurrence.DefinitionRange is not null && Contains(occurrence.Range, position))
            {
                return new LspLocation(uri, occurrence.DefinitionRange);
            }
        }

        return null;
    }

    public LspHover? GetHover(LspPosition position)
    {
        foreach (var occurrence in occurrences)
        {
            if (Contains(occurrence.Range, position))
            {
                if (occurrence.Kind is not null)
                {
                    var typeLabel = occurrence.Kind.Equals("Parameter", StringComparison.Ordinal)
                        ? "Type"
                        : "Returns";
                    var occurrenceDescription = occurrence.DescriptionProvider?.Invoke() ?? occurrence.Description;
                    var description = string.IsNullOrWhiteSpace(occurrenceDescription)
                        ? string.Empty
                        : $"\n\n{occurrenceDescription}";
                    return new LspHover(
                        $"```powershell\n{occurrence.Signature}\n```\n\n" +
                        $"**{occurrence.Kind}** · `{occurrence.Module}`\n\n" +
                        $"{typeLabel}: `{occurrence.TypeName}`{description}",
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
        var diagnostics = CreateDiagnostics(source, syntaxTree).ToList();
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
        var powerShellParser = new PowerShellAnalysisParser(source.GetText(new TextSpan(0, source.Length)));
        var indexedHashtableShapes = new Dictionary<string, TypeSymbol>(StringComparer.OrdinalIgnoreCase);
        PowerShellHashtableAnalyzer.AddOccurrences(source, powerShellParser, indexedHashtableShapes, occurrences);
        PowerShellFunctionAnalyzer.AddOccurrences(
            source,
            powerShellParser,
            variables,
            indexedHashtableShapes,
            occurrences,
            hints,
            diagnostics);

        return new DocumentAnalysis(diagnostics, occurrences, hints);
    }

    internal static LspDiagnostic CreateAnalyzerDiagnostic(
        SourceText source,
        string code,
        string message)
    {
        var position = source.GetLspPosition(0);
        var lspPosition = new LspPosition(position.Line, position.Column);
        return new LspDiagnostic(
            new LspRange(lspPosition, lspPosition),
            Severity: 1,
            Source: "pwr",
            code,
            message);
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
            ArrayExpressionSyntax array => InferArray(array, variables, occurrences, source),
            HashtableExpressionSyntax hashtable => InferHashtable(hashtable, variables, occurrences, source),
            _ => null,
        };

    private static TypeSymbol InferArray(
        ArrayExpressionSyntax expression,
        IReadOnlyDictionary<string, TypeSymbol> variables,
        List<SymbolOccurrence> occurrences,
        SourceText source)
    {
        var elementTypes = expression.Elements
            .Select(element => InferExpression(element, variables, occurrences, source) ?? TypeSymbol.Any)
            .ToArray();
        var elementType = MergeElementTypes(elementTypes);
        return new TypeSymbol($"{elementType.Name}[]", typeof(object[]), ElementType: elementType);
    }

    private static TypeSymbol InferHashtable(
        HashtableExpressionSyntax expression,
        IReadOnlyDictionary<string, TypeSymbol> variables,
        List<SymbolOccurrence> occurrences,
        SourceText source)
    {
        if (expression.Entries.Count == 0)
        {
            return TypeSymbol.Hashtable;
        }

        var properties = new List<TypePropertySymbol>(expression.Entries.Count);
        foreach (var entry in expression.Entries)
        {
            var name = DecodeHashtableKey(entry.Key.Text);
            var type = InferExpression(entry.Value, variables, occurrences, source) ?? TypeSymbol.Any;
            properties.Add(new TypePropertySymbol(name, type, IsOptional: false));
        }

        return CreateStructuralType(properties);
    }

    private static TypeSymbol MergeElementTypes(TypeSymbol[] types)
    {
        if (types.Length == 0)
        {
            return TypeSymbol.Any;
        }

        if (types.All(type => type.Properties is not null))
        {
            var names = types
                .SelectMany(type => type.Properties!)
                .Select(property => property.Name)
                .Distinct(StringComparer.OrdinalIgnoreCase);
            var properties = new List<TypePropertySymbol>();
            foreach (var name in names)
            {
                var matches = types
                    .Select(type => type.Properties!.FirstOrDefault(
                        property => property.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                    .ToArray();
                var present = matches.Where(property => property is not null).ToArray();
                var propertyType = present.Select(property => property!.Type).Distinct().Count() == 1
                    ? present[0]!.Type
                    : TypeSymbol.Any;
                properties.Add(new TypePropertySymbol(name, propertyType, present.Length != types.Length));
            }

            return CreateStructuralType(properties);
        }

        return types.Distinct().Count() == 1 ? types[0] : TypeSymbol.Any;
    }

    private static TypeSymbol CreateStructuralType(IReadOnlyList<TypePropertySymbol> properties)
    {
        var members = string.Join("; ", properties.Select(property =>
            $"{property.Name}{(property.IsOptional ? "?" : string.Empty)}: {property.Type.Name}"));
        return new TypeSymbol($"@{{ {members} }}", typeof(object), properties);
    }

    private static string DecodeHashtableKey(string text) =>
        text.Length >= 2 && text[0] is '\'' or '"' ? text[1..^1] : text;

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

        if (expression.Command.Text.Equals("Get-ChildItem", StringComparison.OrdinalIgnoreCase))
        {
            if (HasCommandParameter(expression, "File")) return TypeSymbol.FileInfo;
            if (HasCommandParameter(expression, "Directory")) return TypeSymbol.DirectoryInfo;
        }

        return BuiltInCommandCatalog.TryGet(expression.Command.Text, out var command)
            ? command.InferenceType
            : TypeSymbol.Any;
    }

    private static bool HasCommandParameter(CommandExpressionSyntax expression, string name) =>
        expression.Arguments.OfType<NameExpressionSyntax>().Any(argument =>
            argument.Identifier.Text.Equals($"-{name}", StringComparison.OrdinalIgnoreCase));

    private static TypeSymbol InferMemberAccess(
        MemberAccessExpressionSyntax expression,
        IReadOnlyDictionary<string, TypeSymbol> variables,
        List<SymbolOccurrence> occurrences,
        SourceText source)
    {
        var inferredReceiver = InferExpression(expression.Expression, variables, occurrences, source);
        var structuralProperty = inferredReceiver?.Properties?.FirstOrDefault(property =>
            property.Name.Equals(expression.Member.Text, StringComparison.OrdinalIgnoreCase));
        if (structuralProperty is not null)
        {
            occurrences.Add(CreateStructuralMemberOccurrence(expression, inferredReceiver!, structuralProperty, source));
            return structuralProperty.Type;
        }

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

    private static SymbolOccurrence CreateStructuralMemberOccurrence(
        MemberAccessExpressionSyntax expression,
        TypeSymbol receiver,
        TypePropertySymbol property,
        SourceText source)
    {
        var span = TextSpan.FromBounds(expression.DotToken.Span.Start, expression.Member.Span.End);
        var start = source.GetLspPosition(span.Start);
        var end = source.GetLspPosition(span.End);
        var optional = property.IsOptional ? " (optional)" : string.Empty;
        return new SymbolOccurrence(
            $".{property.Name}",
            property.Type.Name,
            new LspRange(new LspPosition(start.Line, start.Column), new LspPosition(end.Line, end.Column)),
            $"Duck-typed property{optional} inferred from `{receiver.Name}`.",
            "Property",
            receiver.Name,
            $"{property.Name}{(property.IsOptional ? "?" : string.Empty)}: {property.Type.Name}");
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

    internal static SymbolOccurrence CreateOccurrence(
        SyntaxToken token,
        AutomaticVariableDefinition definition,
        SourceText source) =>
        CreateOccurrence(token.Text, token.Span, definition.DisplayType, definition.Description, source);

    internal static SymbolOccurrence CreateOccurrence(
        string name,
        TextSpan span,
        string typeName,
        string? description,
        SourceText source,
        TextSpan? definitionSpan = null)
    {
        var start = source.GetLspPosition(span.Start);
        var end = source.GetLspPosition(span.End);
        return new SymbolOccurrence(
            name,
            typeName,
            new LspRange(
                new LspPosition(start.Line, start.Column),
                new LspPosition(end.Line, end.Column)),
            description,
            DefinitionRange: definitionSpan is null ? null : CreateRange(definitionSpan.Value, source));
    }

    internal static SymbolOccurrence CreateRichOccurrence(
        string name,
        TextSpan span,
        string typeName,
        string? description,
        string kind,
        string module,
        string signature,
        SourceText source,
        TextSpan? definitionSpan = null,
        Func<string?>? descriptionProvider = null)
    {
        var start = source.GetLspPosition(span.Start);
        var end = source.GetLspPosition(span.End);
        return new SymbolOccurrence(
            name,
            typeName,
            new LspRange(
                new LspPosition(start.Line, start.Column),
                new LspPosition(end.Line, end.Column)),
            description,
            kind,
            module,
            signature,
            definitionSpan is null ? null : CreateRange(definitionSpan.Value, source),
            descriptionProvider);
    }

    private static LspRange CreateRange(TextSpan span, SourceText source)
    {
        var start = source.GetLspPosition(span.Start);
        var end = source.GetLspPosition(span.End);
        return new LspRange(
            new LspPosition(start.Line, start.Column),
            new LspPosition(end.Line, end.Column));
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
        var matchesAvailable = false;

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

            if (!inDoubleQuotedString && current == (byte)'-' && IsMatchOperator(text, position, out var operatorLength))
            {
                matchesAvailable = true;
                position += operatorLength - 1;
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

            var occurrenceSpan = span;
            var occurrenceType = definition.DisplayType;
            var occurrenceDescription = definition.Description;
            if (matchesAvailable && name.Equals("$Matches", StringComparison.OrdinalIgnoreCase) &&
                TryScanMatchesIndex(text, span, out var indexedSpan))
            {
                occurrenceSpan = indexedSpan;
                occurrenceType = TypeSymbol.String.Name;
                occurrenceDescription = "Text captured by the most recent successful regular-expression match.";
                AddCapturedStringMethodOccurrences(source, text, indexedSpan.End, occurrences);
            }

            var start = source.GetLspPosition(occurrenceSpan.Start);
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
                    source.GetText(occurrenceSpan),
                    occurrenceSpan,
                    occurrenceType == definition.DisplayType && priorOccurrence is not null
                        ? priorOccurrence.TypeName
                        : occurrenceType,
                    occurrenceType == definition.DisplayType && priorOccurrence is not null
                        ? priorOccurrence.Description
                        : occurrenceDescription,
                    source);
                occurrences.Add(occurrence);
                latestOccurrences[name] = occurrence;
            }

            position = occurrenceSpan.End - 1;
        }
    }

    private static bool IsMatchOperator(ReadOnlySpan<byte> text, int start, out int length)
    {
        foreach (var candidate in MatchOperators)
        {
            if (start + candidate.Length > text.Length) continue;

            var matches = true;
            for (var index = 0; index < candidate.Length; index++)
            {
                var value = text[start + index];
                var expected = (byte)candidate[index];
                if (value is >= (byte)'A' and <= (byte)'Z') value += (byte)('a' - 'A');
                if (value != expected)
                {
                    matches = false;
                    break;
                }
            }

            var end = start + candidate.Length;
            if (matches && (end == text.Length || !IsParameterNamePart(text[end])))
            {
                length = candidate.Length;
                return true;
            }
        }

        length = 0;
        return false;
    }

    private static readonly string[] MatchOperators =
    [
        "-match", "-cmatch", "-imatch", "-notmatch", "-cnotmatch", "-inotmatch",
    ];

    private static bool TryScanMatchesIndex(
        ReadOnlySpan<byte> text,
        TextSpan variableSpan,
        out TextSpan indexedSpan)
    {
        var position = variableSpan.End;
        if (position >= text.Length || text[position] != (byte)'[')
        {
            indexedSpan = default;
            return false;
        }

        var quote = (byte)0;
        for (position++; position < text.Length; position++)
        {
            var current = text[position];
            if (quote != 0)
            {
                if (current == quote) quote = 0;
                continue;
            }

            if (current is (byte)'\'' or (byte)'"') quote = current;
            else if (current == (byte)']')
            {
                indexedSpan = TextSpan.FromBounds(variableSpan.Start, position + 1);
                return true;
            }
            else if (current is (byte)'\r' or (byte)'\n') break;
        }

        indexedSpan = default;
        return false;
    }

    private static void AddCapturedStringMethodOccurrences(
        SourceText source,
        ReadOnlySpan<byte> text,
        int start,
        List<SymbolOccurrence> occurrences)
    {
        var position = start;
        while (position < text.Length && text[position] == (byte)'.')
        {
            var memberStart = position;
            var nameStart = ++position;
            while (position < text.Length && IsAsciiLetter(text[position])) position++;
            if (position == nameStart) return;

            var name = source.GetText(TextSpan.FromBounds(nameStart, position));
            while (position < text.Length && text[position] is (byte)' ' or (byte)'\t') position++;
            if (position >= text.Length || text[position] != (byte)'(' ||
                !name.Equals("Trim", StringComparison.OrdinalIgnoreCase)) return;

            var closeParenthesis = FindClosingParenthesis(text, position);
            if (closeParenthesis < 0) return;

            var hasArguments = false;
            for (var argumentPosition = position + 1; argumentPosition < closeParenthesis; argumentPosition++)
            {
                if (text[argumentPosition] is not (byte)' ' and not (byte)'\t')
                {
                    hasArguments = true;
                    break;
                }
            }
            occurrences.Add(CreateRichOccurrence(
                $".{name}",
                TextSpan.FromBounds(memberStart, nameStart + name.Length),
                TypeSymbol.String.Name,
                "Returns a copy of the string with leading and trailing characters removed.",
                "Method",
                TypeSymbol.String.Name,
                hasArguments ? "string Trim(params char[] trimChars)" : "string Trim()",
                source));
            position = closeParenthesis + 1;
        }
    }

    private static int FindClosingParenthesis(ReadOnlySpan<byte> text, int openParenthesis)
    {
        var depth = 1;
        var quote = (byte)0;
        for (var position = openParenthesis + 1; position < text.Length; position++)
        {
            var current = text[position];
            if (quote != 0)
            {
                if (current == (byte)'`') position++;
                else if (current == quote) quote = 0;
                continue;
            }

            if (current is (byte)'\'' or (byte)'"') quote = current;
            else if (current == (byte)'(') depth++;
            else if (current == (byte)')' && --depth == 0) return position;
            else if (current is (byte)'\r' or (byte)'\n') return -1;
        }

        return -1;
    }

    private static bool IsAsciiLetter(byte value) =>
        value is >= (byte)'a' and <= (byte)'z' or >= (byte)'A' and <= (byte)'Z';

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
                AddBuiltInCommandParameterOccurrences(source, text, span.End, command, occurrences);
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

    private static void AddBuiltInCommandParameterOccurrences(
        SourceText source,
        ReadOnlySpan<byte> text,
        int start,
        BuiltInCommandDefinition command,
        List<SymbolOccurrence> occurrences)
    {
        var end = FindCommandEnd(text, start);
        var inSingleQuotedString = false;
        var inDoubleQuotedString = false;
        for (var position = start; position < end; position++)
        {
            var current = text[position];
            if (current == (byte)'`' && !inSingleQuotedString)
            {
                position++;
                continue;
            }

            if (!inDoubleQuotedString && current == (byte)'\'')
            {
                inSingleQuotedString = !inSingleQuotedString;
                continue;
            }

            if (!inSingleQuotedString && current == (byte)'"')
            {
                inDoubleQuotedString = !inDoubleQuotedString;
                continue;
            }

            if (inSingleQuotedString || inDoubleQuotedString || current != (byte)'-') continue;

            var parameterEnd = position + 1;
            while (parameterEnd < end && IsParameterNamePart(text[parameterEnd])) parameterEnd++;
            if (parameterEnd == position + 1) continue;

            var parameterSpan = TextSpan.FromBounds(position, parameterEnd);
            var parameterName = source.GetText(TextSpan.FromBounds(position + 1, parameterEnd));
            if (TryGetBuiltInParameter(command, parameterName, out var parameterType))
            {
                occurrences.Add(CreateRichOccurrence(
                    $"-{parameterName}",
                    parameterSpan,
                    parameterType,
                    GetBuiltInParameterDescription(parameterName),
                    "Parameter",
                    command.Name,
                    parameterType == "switch" ? $"-{parameterName}" : $"-{parameterName} <{parameterType}>",
                    source));
            }

            position = parameterEnd - 1;
        }
    }

    private static int FindCommandEnd(ReadOnlySpan<byte> text, int start)
    {
        var parenthesisDepth = 0;
        var inSingleQuotedString = false;
        var inDoubleQuotedString = false;
        for (var position = start; position < text.Length; position++)
        {
            var current = text[position];
            if (current == (byte)'`' && !inSingleQuotedString)
            {
                position++;
                continue;
            }

            if (!inDoubleQuotedString && current == (byte)'\'')
            {
                inSingleQuotedString = !inSingleQuotedString;
                continue;
            }

            if (!inSingleQuotedString && current == (byte)'"')
            {
                inDoubleQuotedString = !inDoubleQuotedString;
                continue;
            }

            if (inSingleQuotedString || inDoubleQuotedString) continue;
            if (current == (byte)'(') parenthesisDepth++;
            else if (current == (byte)')' && parenthesisDepth == 0) return position;
            else if (current == (byte)')') parenthesisDepth--;
            else if (parenthesisDepth == 0 && current is (byte)'\r' or (byte)'\n' or (byte)';' or (byte)'|' or (byte)'}')
            {
                return position;
            }
        }

        return text.Length;
    }

    private static bool TryGetBuiltInParameter(
        BuiltInCommandDefinition command,
        string parameterName,
        out string parameterType) =>
        TryGetBuiltInParameter(command.Syntax, parameterName, out parameterType) ||
        TryGetBuiltInParameter(command.Synopsis, parameterName, out parameterType);

    private static bool TryGetBuiltInParameter(
        string helpText,
        string parameterName,
        out string parameterType)
    {
        var token = $"-{parameterName}";
        var searchStart = 0;
        while (helpText.IndexOf(token, searchStart, StringComparison.OrdinalIgnoreCase) is var index && index >= 0)
        {
            var tokenEnd = index + token.Length;
            if ((index == 0 || !IsParameterNamePart(helpText[index - 1])) &&
                (tokenEnd == helpText.Length || !IsParameterNamePart(helpText[tokenEnd])))
            {
                var typeStart = tokenEnd;
                while (typeStart < helpText.Length &&
                    (char.IsWhiteSpace(helpText[typeStart]) || helpText[typeStart] == ']')) typeStart++;
                if (typeStart < helpText.Length && helpText[typeStart] == '<')
                {
                    var typeEnd = helpText.IndexOf('>', typeStart + 1);
                    if (typeEnd > typeStart + 1)
                    {
                        parameterType = NormalizeBuiltInParameterType(helpText[(typeStart + 1)..typeEnd]);
                        return true;
                    }
                }

                parameterType = "switch";
                return true;
            }

            searchStart = tokenEnd;
        }

        parameterType = string.Empty;
        return false;
    }

    private static string NormalizeBuiltInParameterType(string typeName) => typeName switch
    {
        "String" => "string",
        "String[]" => "string[]",
        "Boolean" => "bool",
        "Int16" or "Int32" => "int",
        "Int64" => "long",
        _ => typeName,
    };

    private static string? GetBuiltInParameterDescription(string parameterName) =>
        parameterName.Equals("LiteralPath", StringComparison.OrdinalIgnoreCase)
            ? "Specifies a path exactly as written. Wildcard characters are not interpreted."
            : null;

    private static bool IsParameterNamePart(byte value) =>
        value is (byte)'_' or (byte)'?' or (byte)'-' or >= (byte)'a' and <= (byte)'z' or
        >= (byte)'A' and <= (byte)'Z' or >= (byte)'0' and <= (byte)'9';

    private static bool IsParameterNamePart(char value) =>
        value is '_' or '?' or '-' || char.IsLetterOrDigit(value);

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
    string? Signature = null,
    LspRange? DefinitionRange = null,
    Func<string?>? DescriptionProvider = null);
