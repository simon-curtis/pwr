using System.Text;
using System.Text.RegularExpressions;

namespace Pwr.LanguageServer;

public sealed record LspTextEdit(LspRange Range, string NewText);
public sealed record LspDocumentSymbol(string Name, string Detail, int Kind, LspRange Range, LspRange SelectionRange);
public sealed record LspWorkspaceSymbol(string Name, string Detail, int Kind, LspLocation Location);
public sealed record LspSignature(string Label, IReadOnlyList<string> Parameters, int ActiveParameter);
public sealed record LspSemanticToken(int Line, int Character, int Length, int TokenType, int Modifiers = 0);
public sealed record LspFoldingRange(int StartLine, int StartCharacter, int EndLine, int EndCharacter, string? Kind = null);
public sealed record LspCallHierarchyItem(string Name, string Detail, int Kind, string Uri, LspRange Range, LspRange SelectionRange);
public sealed record LspCallHierarchyCall(LspCallHierarchyItem Item, IReadOnlyList<LspRange> FromRanges);

public static partial class EditorFeatureProvider
{
    public static SymbolOccurrence? FindSymbol(DocumentAnalysis analysis, LspPosition position) =>
        analysis.Occurrences.FirstOrDefault(occurrence => Contains(occurrence.Range, position));

    public static SymbolOccurrence? FindRenameTarget(DocumentAnalysis analysis, LspPosition position)
    {
        var occurrence = FindSymbol(analysis, position);
        return occurrence?.DefinitionRange is null ? null : occurrence;
    }

    public static IReadOnlyList<SymbolOccurrence> FindReferences(
        DocumentAnalysis analysis, LspPosition position, bool includeDeclaration)
    {
        var target = FindSymbol(analysis, position);
        if (target is null) return [];
        var definition = target.DefinitionRange ?? target.Range;
        return analysis.Occurrences
            .Where(candidate => candidate.Name.Equals(target.Name, StringComparison.OrdinalIgnoreCase) &&
                candidate.DefinitionRange == target.DefinitionRange &&
                (includeDeclaration || candidate.Range != definition))
            .DistinctBy(candidate => candidate.Range)
            .OrderBy(candidate => candidate.Range.Start.Line)
            .ThenBy(candidate => candidate.Range.Start.Character)
            .ToArray();
    }

    public static IReadOnlyList<LspTextEdit> Rename(DocumentAnalysis analysis, LspPosition position, string newName)
    {
        if (string.IsNullOrWhiteSpace(newName)) return [];
        var target = FindSymbol(analysis, position);
        if (target is null || target.DefinitionRange is null) return [];
        var replacement = target.Name.StartsWith('$') && !newName.StartsWith('$') ? $"${newName}" : newName;
        return FindReferences(analysis, position, true)
            .Select(reference => new LspTextEdit(reference.Range, replacement))
            .ToArray();
    }

    public static IReadOnlyList<LspDocumentSymbol> GetDocumentSymbols(DocumentAnalysis analysis) =>
        analysis.Occurrences
            .Where(occurrence => occurrence.DefinitionRange is not null && occurrence.Range == occurrence.DefinitionRange)
            .DistinctBy(occurrence => (occurrence.Name.ToUpperInvariant(), occurrence.Range))
            .Select(occurrence => new LspDocumentSymbol(
                occurrence.Name, occurrence.Signature ?? occurrence.TypeName, SymbolKind(occurrence),
                occurrence.Range, occurrence.Range))
            .OrderBy(symbol => symbol.Range.Start.Line)
            .ThenBy(symbol => symbol.Range.Start.Character)
            .ToArray();

    public static LspSignature? GetSignature(DocumentAnalysis analysis, LspPosition position)
    {
        var lineCandidates = analysis.Occurrences.Where(occurrence =>
            occurrence.Range.Start.Line == position.Line && occurrence.Range.Start.Character <= position.Character &&
            occurrence.Signature is not null && occurrence.Kind is "Function" or "Cmdlet" or "Command").ToArray();
        var command = lineCandidates.LastOrDefault();
        if (command?.Signature is null) return null;
        var parameters = ParameterRegex().Matches(command.Signature).Select(match => match.Value).Distinct().ToArray();
        var active = analysis.Occurrences.Count(occurrence => occurrence.Range.Start.Line == position.Line &&
            occurrence.Range.Start.Character > command.Range.End.Character &&
            occurrence.Range.End.Character <= position.Character && occurrence.Name.StartsWith('-'));
        return new LspSignature(command.Signature, parameters, Math.Min(active, Math.Max(0, parameters.Length - 1)));
    }

    public static IReadOnlyList<LspTextEdit> Format(string text)
    {
        var normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var formatted = string.Join(Environment.NewLine, normalized.Split('\n').Select(line => line.TrimEnd()));
        if (formatted.Length > 0 && !formatted.EndsWith(Environment.NewLine, StringComparison.Ordinal)) formatted += Environment.NewLine;
        if (formatted == text) return [];
        var lines = normalized.Split('\n');
        return [new LspTextEdit(new LspRange(new(0, 0), new(lines.Length - 1, lines[^1].Length)), formatted)];
    }

    public static IReadOnlyList<LspFoldingRange> GetFoldingRanges(string text)
    {
        var result = new List<LspFoldingRange>();
        var stack = new Stack<(int Line, int Character)>();
        var line = 0;
        var character = 0;
        var inString = false;
        var quote = '\0';
        for (var index = 0; index < text.Length; index++)
        {
            var current = text[index];
            if (current == '\n') { line++; character = 0; continue; }
            if (!inString && current == '#') { while (index < text.Length && text[index] != '\n') index++; line++; character = 0; continue; }
            if (current is '\'' or '"') { if (!inString) { inString = true; quote = current; } else if (quote == current) inString = false; }
            if (!inString && current == '{') stack.Push((line, character));
            else if (!inString && current == '}' && stack.TryPop(out var start) && line > start.Line)
                result.Add(new(start.Line, start.Character, line, character));
            character++;
        }
        return result.OrderBy(range => range.StartLine).ThenBy(range => range.StartCharacter).ToArray();
    }

    public static IReadOnlyList<LspSemanticToken> GetSemanticTokens(string text, DocumentAnalysis analysis)
    {
        var result = new List<LspSemanticToken>();
        foreach (Match match in LexicalTokenRegex().Matches(text))
        {
            var before = text.AsSpan(0, match.Index);
            var line = before.Count('\n');
            var lastNewLine = before.LastIndexOf('\n');
            var character = match.Index - (lastNewLine < 0 ? 0 : lastNewLine + 1);
            var value = match.Value;
            var type = value[0] == '#' ? 5 : value[0] is '\'' or '"' ? 4 : value[0] == '$' ? 1 :
                char.IsDigit(value[0]) ? 6 : IsKeyword(value) ? 0 : 3;
            if (type == 3)
            {
                var occurrence = FindSymbol(analysis, new(line, character));
                type = occurrence?.Kind is "Function" or "Cmdlet" or "Command" ? 2 : 3;
            }
            result.Add(new(line, character, value.Length, type));
        }
        return result;
    }

    public static IReadOnlyList<LspCallHierarchyItem> PrepareCallHierarchy(DocumentAnalysis analysis, string uri, LspPosition position)
    {
        var symbol = FindSymbol(analysis, position);
        if (symbol?.Kind != "Function" || symbol.DefinitionRange is null) return [];
        return [ToCallItem(symbol, uri)];
    }

    internal static IReadOnlyList<LspCallHierarchyCall> GetIncomingCalls(
        IReadOnlyDictionary<string, DocumentState> documents, string name)
    {
        var results = new List<LspCallHierarchyCall>();
        foreach (var (uri, state) in documents)
        {
            var calls = state.Analysis.Occurrences.Where(occurrence => occurrence.Kind == "Function" &&
                occurrence.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && occurrence.Range != occurrence.DefinitionRange).ToArray();
            foreach (var group in calls.Select(call => (Call: call, Owner: FindContainingFunction(state.Text, state.Analysis, call.Range.Start)))
                .Where(item => item.Owner is not null).GroupBy(item => item.Owner!))
                results.Add(new(ToCallItem(group.Key, uri), group.Select(item => item.Call.Range).ToArray()));
        }
        return results;
    }

    public static IReadOnlyList<LspCallHierarchyCall> GetOutgoingCalls(DocumentAnalysis analysis, string text, string uri, LspPosition position)
    {
        var owner = FindSymbol(analysis, position);
        if (owner?.DefinitionRange is null) return [];
        var body = FindFunctionBodyRange(text, owner);
        return analysis.Occurrences.Where(item => item.Kind == "Function" && item.Range != item.DefinitionRange &&
                (body is null || Contains(body, item.Range.Start)))
            .GroupBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .Select(group => new LspCallHierarchyCall(ToCallItem(group.First(), uri), group.Select(item => item.Range).ToArray())).ToArray();
    }

    private static SymbolOccurrence? FindContainingFunction(string text, DocumentAnalysis analysis, LspPosition position) =>
        analysis.Occurrences.Where(item => item.Kind == "Function" && item.Range == item.DefinitionRange)
            .LastOrDefault(item => FindFunctionBodyRange(text, item) is { } body && Contains(body, position));

    private static LspRange? FindFunctionBodyRange(string text, SymbolOccurrence function)
    {
        var startOffset = GetOffset(text, function.Range.End);
        var open = text.IndexOf('{', startOffset);
        if (open < 0) return null;
        var depth = 0;
        for (var index = open; index < text.Length; index++)
        {
            if (text[index] == '{') depth++;
            else if (text[index] == '}' && --depth == 0) return new(GetPosition(text, open), GetPosition(text, index));
        }
        return null;
    }

    private static int GetOffset(string text, LspPosition position)
    {
        var offset = 0;
        for (var line = 0; line < position.Line && offset < text.Length; line++)
        { var next = text.IndexOf('\n', offset); offset = next < 0 ? text.Length : next + 1; }
        return Math.Min(text.Length, offset + position.Character);
    }

    private static LspPosition GetPosition(string text, int offset)
    {
        var line = text.AsSpan(0, offset).Count('\n');
        var lastNewLine = text.AsSpan(0, offset).LastIndexOf('\n');
        return new(line, offset - (lastNewLine < 0 ? 0 : lastNewLine + 1));
    }

    private static LspCallHierarchyItem ToCallItem(SymbolOccurrence occurrence, string uri) =>
        new(occurrence.Name, occurrence.Signature ?? occurrence.TypeName, 12, uri,
            occurrence.DefinitionRange ?? occurrence.Range, occurrence.DefinitionRange ?? occurrence.Range);

    private static int SymbolKind(SymbolOccurrence occurrence) => occurrence.Kind switch
    { "Function" => 12, "Parameter" => 13, "Property" => 7, "Method" => 6, _ => 13 };
    private static bool Contains(LspRange range, LspPosition position) => Compare(position, range.Start) >= 0 && Compare(position, range.End) <= 0;
    private static int Compare(LspPosition left, LspPosition right) => left.Line != right.Line ? left.Line.CompareTo(right.Line) : left.Character.CompareTo(right.Character);
    private static bool IsKeyword(string value) => Keywords.Contains(value);
    private static readonly HashSet<string> Keywords = new(StringComparer.OrdinalIgnoreCase)
    { "function", "param", "if", "elseif", "else", "foreach", "for", "while", "do", "until", "switch", "try", "catch", "finally", "throw", "return", "break", "continue", "exit", "let", "in" };

    [GeneratedRegex(@"-[A-Za-z][A-Za-z0-9_-]*")]
    private static partial Regex ParameterRegex();
    [GeneratedRegex("""#[^\r\n]*|'(?:''|[^'])*'|"(?:`.|[^"])*"|\$\{?\w+\}?|\b\d+(?:\.\d+)?\b|\b[A-Za-z_][\w-]*\b""", RegexOptions.CultureInvariant)]
    private static partial Regex LexicalTokenRegex();
}
