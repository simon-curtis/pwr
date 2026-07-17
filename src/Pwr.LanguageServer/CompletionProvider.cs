namespace Pwr.LanguageServer;

internal static class CompletionProvider
{
    private static readonly string[] Keywords =
    [
        "begin", "break", "catch", "class", "continue", "data", "define", "do", "dynamicparam",
        "else", "elseif", "end", "enum", "exit", "filter", "finally", "for", "foreach", "from",
        "function", "if", "in", "let", "param", "process", "return", "switch", "throw", "trap",
        "try", "until", "using", "var", "while", "workflow",
    ];

    public static IReadOnlyList<LspCompletionItem> GetCompletions(
        string text,
        DocumentAnalysis analysis,
        LspPosition position)
    {
        var prefix = GetPrefix(text, position);
        var variableContext = prefix.StartsWith('$');
        var items = new Dictionary<string, LspCompletionItem>(StringComparer.OrdinalIgnoreCase);

        foreach (var occurrence in analysis.Occurrences)
        {
            if (occurrence.Name.StartsWith('$') &&
                occurrence.DefinitionRange is { } definitionRange &&
                Compare(definitionRange.Start, position) <= 0)
            {
                Add(items, new LspCompletionItem(occurrence.Name, 6, occurrence.TypeName, occurrence.Description));
            }
            else if (!variableContext && occurrence.Kind is "Function" or "Command")
            {
                Add(items, new LspCompletionItem(occurrence.Name, 3, occurrence.Signature, occurrence.Description));
            }
        }

        foreach (var variable in AutomaticVariableCatalog.Definitions)
        {
            Add(items, new LspCompletionItem(variable.Name, 6, variable.DisplayType, variable.Description));
        }

        if (!variableContext)
        {
            foreach (var command in BuiltInCommandCatalog.Definitions)
            {
                Add(items, new LspCompletionItem(command.Name, 3, command.Syntax, command.Synopsis));
            }

            foreach (var keyword in Keywords)
            {
                Add(items, new LspCompletionItem(keyword, 14, "PowerShell keyword"));
            }
        }

        return items.Values
            .Where(item => item.Label.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .OrderBy(item => item.Label, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static void Add(Dictionary<string, LspCompletionItem> items, LspCompletionItem item) =>
        items.TryAdd(item.Label, item);

    private static string GetPrefix(string text, LspPosition position)
    {
        if (position.Line < 0 || position.Character < 0)
        {
            return string.Empty;
        }

        var lineStart = 0;
        for (var line = 0; line < position.Line; line++)
        {
            var newline = text.IndexOf('\n', lineStart);
            if (newline < 0)
            {
                return string.Empty;
            }

            lineStart = newline + 1;
        }

        var lineEnd = text.IndexOf('\n', lineStart);
        if (lineEnd < 0)
        {
            lineEnd = text.Length;
        }

        var cursor = Math.Min(lineStart + position.Character, lineEnd);
        var start = cursor;
        while (start > lineStart && IsCompletionCharacter(text[start - 1]))
        {
            start--;
        }

        return text[start..cursor];
    }

    private static bool IsCompletionCharacter(char value) =>
        value == '$' || value == '_' || value == '-' || value == '?' || char.IsLetterOrDigit(value);

    private static int Compare(LspPosition left, LspPosition right)
    {
        var line = left.Line.CompareTo(right.Line);
        return line != 0 ? line : left.Character.CompareTo(right.Character);
    }
}
