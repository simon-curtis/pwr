using System.Text;
using System.Text.RegularExpressions;
using Pwr.Language.Semantics;
using Pwr.Language.Text;

namespace Pwr.LanguageServer;

internal static partial class PowerShellHashtableAnalyzer
{
    public static void AddOccurrences(SourceText source, List<SymbolOccurrence> occurrences)
    {
        try
        {
            AddOccurrencesCore(source, occurrences);
        }
        catch (RegexMatchTimeoutException)
        {
            // Semantic enrichment is best-effort; pathological input must not take down the LSP.
        }
    }

    private static void AddOccurrencesCore(SourceText source, List<SymbolOccurrence> occurrences)
    {
        var text = source.GetText(new TextSpan(0, source.Length));
        var states = new Dictionary<string, HashtableState>(StringComparer.OrdinalIgnoreCase);
        var snapshots = new List<HashtableSnapshot>();
        var events = EmptyHashtableRegex().Matches(text)
            .Cast<Match>()
            .Select(match => new HashtableEvent(match.Index, IsInitialization: true, match))
            .Concat(HashtableMutationRegex().Matches(text)
                .Cast<Match>()
                .Select(match => new HashtableEvent(match.Index, IsInitialization: false, match)))
            .OrderBy(item => item.Position);

        foreach (var item in events)
        {
            var variable = item.Match.Groups[1];
            if (item.IsInitialization)
            {
                states[variable.Value] = new HashtableState(
                    CreateUtf8Span(text, variable.Index, variable.Length),
                    new Dictionary<string, TypePropertySymbol>(StringComparer.OrdinalIgnoreCase));
                continue;
            }

            if (!states.TryGetValue(variable.Value, out var state)) continue;

            var key = item.Match.Groups[3];
            var valueType = InferValueType(item.Match.Groups[4].Value);
            state.Properties[key.Value] = new TypePropertySymbol(key.Value, valueType, IsOptional: true);
            var type = CreateStructuralType(state.Properties.Values);
            snapshots.Add(new HashtableSnapshot(item.Position, variable.Value, type, state.DefinitionSpan));
            occurrences.Add(DocumentAnalyzer.CreateRichOccurrence(
                key.Value,
                CreateUtf8Span(text, key.Index, key.Length),
                valueType.Name,
                "Hashtable entry inferred from an indexed assignment.",
                "Property",
                "hashtable",
                $"{key.Value}?: {valueType.Name}",
                source,
                CreateUtf8Span(text, key.Index, key.Length)));
        }

        AddVariableOccurrences(source, text, snapshots, occurrences);
    }

    private static void AddVariableOccurrences(
        SourceText source,
        string text,
        IReadOnlyList<HashtableSnapshot> snapshots,
        List<SymbolOccurrence> occurrences)
    {
        foreach (Match variable in VariableRegex().Matches(text))
        {
            var snapshot = snapshots.LastOrDefault(item =>
                item.Position <= variable.Index &&
                item.Name.Equals(variable.Value, StringComparison.OrdinalIgnoreCase));
            if (snapshot is null) continue;

            var occurrence = DocumentAnalyzer.CreateOccurrence(
                variable.Value,
                CreateUtf8Span(text, variable.Index, variable.Length),
                snapshot.Type.Name,
                "Hashtable shape inferred from indexed assignments.",
                source,
                snapshot.DefinitionSpan);
            occurrences.RemoveAll(existing => existing.Range == occurrence.Range);
            occurrences.Add(occurrence);
        }
    }

    private static TypeSymbol InferValueType(string expression)
    {
        var value = expression.Trim();
        if (value.StartsWith("[string]", StringComparison.OrdinalIgnoreCase) ||
            value.Length > 0 && value[0] is '\'' or '"') return TypeSymbol.String;
        if (value.StartsWith("[bool]", StringComparison.OrdinalIgnoreCase) ||
            value.Equals("$true", StringComparison.OrdinalIgnoreCase) ||
            value.Equals("$false", StringComparison.OrdinalIgnoreCase)) return TypeSymbol.Bool;
        if (value.StartsWith("[int]", StringComparison.OrdinalIgnoreCase) || long.TryParse(value, out _))
        {
            return TypeSymbol.Int;
        }

        return TypeSymbol.Any;
    }

    private static TypeSymbol CreateStructuralType(IEnumerable<TypePropertySymbol> properties)
    {
        var propertyArray = properties.ToArray();
        var members = string.Join("; ", propertyArray.Select(property =>
            $"{property.Name}{(property.IsOptional ? "?" : string.Empty)}: {property.Type.Name}"));
        return new TypeSymbol($"@{{ {members} }}", typeof(object), propertyArray);
    }

    private static TextSpan CreateUtf8Span(string text, int start, int length)
    {
        var byteStart = Encoding.UTF8.GetByteCount(text.AsSpan(0, start));
        var byteLength = Encoding.UTF8.GetByteCount(text.AsSpan(start, length));
        return new TextSpan(byteStart, byteLength);
    }

    [GeneratedRegex(@"(?im)(\$[\w?]+)\s*=\s*(?:\[ordered\]\s*)?@\{\s*\}", RegexOptions.None, 100)]
    private static partial Regex EmptyHashtableRegex();

    [GeneratedRegex("""(?im)(\$[\w?]+)\s*\[\s*(['"])([^'"\r\n]+)\2\s*\]\s*=\s*([^\r\n;}]+)""", RegexOptions.None, 100)]
    private static partial Regex HashtableMutationRegex();

    [GeneratedRegex(@"(?i)\$[\w?]+", RegexOptions.None, 100)]
    private static partial Regex VariableRegex();

    private sealed record HashtableEvent(int Position, bool IsInitialization, Match Match);

    private sealed record HashtableSnapshot(int Position, string Name, TypeSymbol Type, TextSpan DefinitionSpan);

    private sealed record HashtableState(
        TextSpan DefinitionSpan,
        Dictionary<string, TypePropertySymbol> Properties);
}
