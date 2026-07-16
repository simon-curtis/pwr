using System.Text;
using Pwr.Language.Semantics;
using Pwr.Language.Text;

namespace Pwr.LanguageServer;

internal static class PowerShellHashtableAnalyzer
{
    public static void AddOccurrences(
        SourceText source,
        PowerShellAnalysisParser parser,
        Dictionary<string, TypeSymbol> indexedShapes,
        List<SymbolOccurrence> occurrences)
    {
        AddOccurrencesCore(source, parser, indexedShapes, occurrences);
    }

    private static void AddOccurrencesCore(
        SourceText source,
        PowerShellAnalysisParser parser,
        Dictionary<string, TypeSymbol> indexedShapes,
        List<SymbolOccurrence> occurrences)
    {
        var text = source.GetText(new TextSpan(0, source.Length));
        var states = new Dictionary<string, HashtableState>(StringComparer.OrdinalIgnoreCase);
        var snapshots = new List<HashtableSnapshot>();
        var events = parser.ParseEmptyHashtableAssignments()
            .Select(assignment => new HashtableEvent(
                assignment.Position,
                assignment.Variable,
                KeyStart: -1,
                KeyLength: 0,
                ValueStart: -1,
                ValueLength: 0))
            .Concat(parser.ParseHashtableMutations().Select(mutation => new HashtableEvent(
                mutation.Position,
                mutation.Variable,
                mutation.KeyStart,
                mutation.KeyLength,
                mutation.ValueStart,
                mutation.ValueLength)))
            .OrderBy(item => item.Position);

        foreach (var item in events)
        {
            var variableName = text.Substring(item.Variable.Start, item.Variable.Length);
            if (item.KeyStart < 0)
            {
                states[variableName] = new HashtableState(
                    CreateUtf8Span(text, item.Variable.Start, item.Variable.Length),
                    new Dictionary<string, TypePropertySymbol>(StringComparer.OrdinalIgnoreCase));
                continue;
            }

            if (!states.TryGetValue(variableName, out var state)) continue;

            var key = text.Substring(item.KeyStart, item.KeyLength);
            var valueType = InferValueType(text.Substring(item.ValueStart, item.ValueLength));
            state.Properties[key] = new TypePropertySymbol(key, valueType, IsOptional: true);
            var type = CreateStructuralType(state.Properties.Values);
            indexedShapes[variableName] = type;
            snapshots.Add(new HashtableSnapshot(item.Position, variableName, type, state.DefinitionSpan));
            occurrences.Add(DocumentAnalyzer.CreateRichOccurrence(
                key,
                CreateUtf8Span(text, item.KeyStart, item.KeyLength),
                valueType.Name,
                "Hashtable entry inferred from an indexed assignment.",
                "Property",
                "hashtable",
                $"{key}?: {valueType.Name}",
                source,
                CreateUtf8Span(text, item.KeyStart, item.KeyLength)));
        }

        AddVariableOccurrences(source, text, parser.Variables, snapshots, occurrences);
    }

    private static void AddVariableOccurrences(
        SourceText source,
        string text,
        IEnumerable<PowerShellAnalysisToken> variables,
        IReadOnlyList<HashtableSnapshot> snapshots,
        List<SymbolOccurrence> occurrences)
    {
        foreach (var variable in variables)
        {
            var variableName = text.Substring(variable.Start, variable.Length);
            var snapshot = snapshots.LastOrDefault(item =>
                item.Position <= variable.Start &&
                item.Name.Equals(variableName, StringComparison.OrdinalIgnoreCase));
            if (snapshot is null) continue;

            var occurrence = DocumentAnalyzer.CreateOccurrence(
                variableName,
                CreateUtf8Span(text, variable.Start, variable.Length),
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

    private sealed record HashtableEvent(
        int Position,
        PowerShellAnalysisToken Variable,
        int KeyStart,
        int KeyLength,
        int ValueStart,
        int ValueLength);

    private sealed record HashtableSnapshot(int Position, string Name, TypeSymbol Type, TextSpan DefinitionSpan);

    private sealed record HashtableState(
        TextSpan DefinitionSpan,
        Dictionary<string, TypePropertySymbol> Properties);
}
