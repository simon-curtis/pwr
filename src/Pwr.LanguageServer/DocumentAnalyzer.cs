using Pwr.Language;
using Pwr.Language.Linting;
using Pwr.Language.Semantics;
using Pwr.Language.Syntax;
using Pwr.Language.Text;

namespace Pwr.LanguageServer;

public sealed record LspPosition(int Line, int Character);

public sealed record LspRange(LspPosition Start, LspPosition End);

public sealed record LspDiagnostic(LspRange Range, int Severity, string Source, string Code, string Message);

public sealed record LspHover(string Value, LspRange Range);

public sealed record LspInlayHint(LspPosition Position, string Label, int Kind);

public sealed record LspLocation(string Uri, LspRange Range);

public sealed record LspCompletionItem(
    string Label,
    int Kind,
    string? Detail = null,
    string? Documentation = null,
    LspRange? TextEditRange = null,
    string? NewText = null);

public sealed class DocumentAnalysis(
    IReadOnlyList<LspDiagnostic> diagnostics,
    IReadOnlyList<SymbolOccurrence> occurrences,
    IReadOnlyList<LspInlayHint> inlayHints)
{
    public IReadOnlyList<LspDiagnostic> Diagnostics { get; } = diagnostics;

    public IReadOnlyList<LspInlayHint> InlayHints { get; } = inlayHints;

    internal IReadOnlyList<SymbolOccurrence> Occurrences { get; } = occurrences;

    public LspLocation? GetDefinition(LspPosition position, string uri)
    {
        foreach (var occurrence in Occurrences)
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
        foreach (var occurrence in Occurrences)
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
    private readonly record struct ScopedParameter(
        string Name,
        int DeclarationStart,
        int ScopeStart,
        int ScopeEnd);

    public static IReadOnlyList<LspDiagnostic> Analyze(string uri, string text) =>
        AnalyzeDocument(uri, text).Diagnostics;

    public static DocumentAnalysis AnalyzeDocument(string uri, string text)
    {
        var source = SourceText.From(text, uri);
        var options = IsTypedDocument(uri) ? LanguageOptions.Typed : LanguageOptions.PowerShell;
        using var compilation = Compilation.CreateScript(source, options);
        var semanticModel = compilation.GetSemanticModel(new LanguageServerSemanticResolver());
        var diagnostics = CreateDiagnostics(source, compilation.GetDiagnostics(semanticModel)).ToList();
        diagnostics.AddRange(CreateLintDiagnostics(source, Linter.Analyze(compilation, semanticModel)));
        var compilerOccurrences = semanticModel.Occurrences
            .Where(occurrence => occurrence.ScopeDepth == 0 &&
                occurrence.Symbol.Kind is not (SemanticSymbolKind.Function or SemanticSymbolKind.Parameter))
            .OrderBy(occurrence => occurrence.Span.Start)
            .ThenByDescending(occurrence => occurrence.Span.Length)
            .ToArray();
        var occurrences = compilerOccurrences
            .Select(occurrence => CreateOccurrence(occurrence, source))
            .ToList();
        var hints = new List<LspInlayHint>();
        foreach (var occurrence in compilerOccurrences)
        {
            if ((occurrence.Role == SemanticOccurrenceRole.Write ||
                 occurrence.Role == SemanticOccurrenceRole.Declaration && occurrence.Symbol.Type == TypeSymbol.Any) &&
                occurrence.Type != TypeSymbol.Any && occurrence.Type != TypeSymbol.Null &&
                occurrence.Type != TypeSymbol.Error)
            {
                var hintPosition = source.GetLspPosition(occurrence.Span.End);
                hints.Add(new LspInlayHint(
                    new LspPosition(hintPosition.Line, hintPosition.Column),
                    $": {occurrence.Type.Name}",
                    Kind: 1));
            }
        }

        var variables = new Dictionary<string, TypeSymbol>(semanticModel.Variables, StringComparer.OrdinalIgnoreCase);

        AddAutomaticVariableOccurrences(source, occurrences);
        var compilerCommandStarts = compilerOccurrences
            .Where(occurrence => occurrence.Symbol.Kind == SemanticSymbolKind.Command)
            .Select(occurrence => occurrence.Span.Start)
            .ToHashSet();
        AddBuiltInCommandOccurrences(source, occurrences, compilerCommandStarts);
        var powerShellParser = new PowerShellAnalysisParser(text);
        var indexedHashtableShapes = new Dictionary<string, TypeSymbol>(StringComparer.OrdinalIgnoreCase);
        PowerShellHashtableAnalyzer.AddOccurrences(source, powerShellParser, indexedHashtableShapes, occurrences);
        PowerShellFunctionAnalyzer.AddOccurrences(
            source,
            text,
            powerShellParser,
            variables,
            indexedHashtableShapes,
            occurrences,
            hints,
            diagnostics);
        AddUndeclaredVariableDiagnostics(source, text, powerShellParser, occurrences, diagnostics);

        return new DocumentAnalysis(diagnostics, occurrences, hints);
    }

    private static void AddUndeclaredVariableDiagnostics(
        SourceText source,
        string text,
        PowerShellAnalysisParser parser,
        IReadOnlyList<SymbolOccurrence> occurrences,
        List<LspDiagnostic> diagnostics)
    {
        var scopedParameters = new List<ScopedParameter>();
        foreach (var parameter in parser.ParseScopedParameters())
        {
            scopedParameters.Add(new ScopedParameter(
                text.Substring(parameter.Variable.Start, parameter.Variable.Length),
                parameter.Variable.Start,
                parameter.ScopeStart,
                parameter.ScopeEnd));
        }

        var firstDefinitions = new Dictionary<string, LspPosition>(StringComparer.OrdinalIgnoreCase);
        foreach (var occurrence in occurrences)
        {
            var definition = occurrence.DefinitionRange?.Start;
            if (definition is not null &&
                (!firstDefinitions.TryGetValue(occurrence.Name, out var current) ||
                 Compare(definition, current) < 0))
            {
                firstDefinitions[occurrence.Name] = definition;
            }
        }

        foreach (var variable in parser.Variables)
        {
            var byteStart = System.Text.Encoding.UTF8.GetByteCount(text.AsSpan(0, variable.Start));
            var byteLength = System.Text.Encoding.UTF8.GetByteCount(text.AsSpan(variable.Start, variable.Length));
            var start = source.GetLspPosition(byteStart);
            var end = source.GetLspPosition(byteStart + byteLength);
            var range = new LspRange(
                new LspPosition(start.Line, start.Column),
                new LspPosition(end.Line, end.Column));
            var name = text.Substring(variable.Start, variable.Length);
            var isScopedParameter = false;
            foreach (var parameter in scopedParameters)
            {
                if (parameter.Name.Equals(name, StringComparison.OrdinalIgnoreCase) &&
                    variable.Start >= parameter.DeclarationStart &&
                    variable.Start >= parameter.ScopeStart &&
                    variable.End <= parameter.ScopeEnd)
                {
                    isScopedParameter = true;
                    break;
                }
            }

            if (isScopedParameter)
            {
                continue;
            }

            if (!firstDefinitions.TryGetValue(name, out var firstDefinition) ||
                Compare(firstDefinition, range.Start) <= 0)
            {
                continue;
            }

            diagnostics.Add(new LspDiagnostic(
                range,
                Severity: 1,
                Source: "pwr",
                Code: "PWR1003",
                Message: $"Variable '{name}' is used before it is assigned."));
        }
    }

    private static int Compare(LspPosition left, LspPosition right)
    {
        var line = left.Line.CompareTo(right.Line);
        return line != 0 ? line : left.Character.CompareTo(right.Character);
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

    private static LspDiagnostic[] CreateDiagnostics(
        SourceText source,
        IReadOnlyList<Pwr.Language.Diagnostics.Diagnostic> compilerDiagnostics)
    {
        var diagnostics = new LspDiagnostic[compilerDiagnostics.Count];
        for (var index = 0; index < diagnostics.Length; index++)
        {
            var diagnostic = compilerDiagnostics[index];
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

    private static LspDiagnostic[] CreateLintDiagnostics(
        SourceText source,
        IReadOnlyList<LintDiagnostic> lintDiagnostics)
    {
        var diagnostics = new LspDiagnostic[lintDiagnostics.Count];
        for (var index = 0; index < diagnostics.Length; index++)
        {
            var diagnostic = lintDiagnostics[index];
            var start = source.GetLspPosition(diagnostic.Span.Start);
            var end = source.GetLspPosition(diagnostic.Span.End);
            diagnostics[index] = new LspDiagnostic(
                new LspRange(
                    new LspPosition(start.Line, start.Column),
                    new LspPosition(end.Line, end.Column)),
                diagnostic.Severity == LintSeverity.Error ? 1 : 2,
                "pwr",
                diagnostic.Id,
                diagnostic.Message);
        }

        return diagnostics;
    }

    private static SymbolOccurrence CreateOccurrence(SyntaxToken token, TypeSymbol type, SourceText source)
        => CreateOccurrence(token.Text, token.Span, type.Name, description: null, source);

    private static SymbolOccurrence CreateOccurrence(
        SemanticOccurrence occurrence,
        SourceText source)
    {
        var symbol = occurrence.Symbol;
        var typeName = symbol.Kind == SemanticSymbolKind.Variable && symbol.DeclarationSpan is not null
            ? occurrence.Type.Name
            : symbol.DisplayType;
        var kind = symbol.DisplayKind ?? symbol.Kind switch
        {
            SemanticSymbolKind.Command => "Cmdlet",
            SemanticSymbolKind.Property => "Property",
            SemanticSymbolKind.Method => "Method",
            SemanticSymbolKind.Parameter => "Parameter",
            _ => null,
        };
        return kind is null
            ? CreateOccurrence(
                symbol.Name,
                occurrence.Span,
                typeName,
                symbol.Description,
                source,
                symbol.DeclarationSpan)
            : CreateRichOccurrence(
                symbol.Name,
                occurrence.Span,
                typeName,
                symbol.Description,
                kind,
                symbol.Module ?? "PWR",
                symbol.Signature ?? symbol.Name,
                source,
                symbol.DeclarationSpan,
                symbol.DescriptionProvider);
    }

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
        List<SymbolOccurrence> occurrences,
        HashSet<int> compilerCommandStarts)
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
                if (!compilerCommandStarts.Contains(span.Start))
                {
                    occurrences.Add(CreateCommandOccurrence(
                        token,
                        span,
                        command,
                        source,
                        GetNamedArguments(text, span.End, FindCommandEnd(text, span.End))));
                }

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
        SourceText source,
        IReadOnlyList<string>? arguments = null)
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
            arguments is null ? command.Syntax : BuiltInCommandCatalog.SelectSyntax(command, arguments));
    }

    private static List<string> GetNamedArguments(ReadOnlySpan<byte> text, int start, int end)
    {
        var arguments = new List<string>();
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

            if (inSingleQuotedString || inDoubleQuotedString || current != (byte)'-')
            {
                continue;
            }

            var argumentStart = position++;
            while (position < end && (char.IsLetterOrDigit((char)text[position]) || text[position] == (byte)'_'))
            {
                position++;
            }

            if (position > argumentStart + 1)
            {
                arguments.Add(System.Text.Encoding.UTF8.GetString(text[argumentStart..position]));
            }
        }

        return arguments;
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
