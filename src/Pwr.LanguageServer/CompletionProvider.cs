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

        if (!variableContext && TryGetCommandName(text, position, out var commandName))
        {
            var function = analysis.Occurrences.FirstOrDefault(occurrence =>
                occurrence.Kind == "Function" &&
                occurrence.Name.Equals(commandName, StringComparison.OrdinalIgnoreCase));
            if (function?.Signature is { } signature)
            {
                foreach (var parameter in ParseFunctionParameters(signature))
                {
                    Add(items, parameter with
                    {
                        TextEditRange = new LspRange(
                            new LspPosition(position.Line, position.Character - prefix.Length),
                            position),
                        NewText = parameter.Label,
                    });
                }

                return Filter(items, prefix);
            }
        }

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

        return Filter(items, prefix);
    }

    private static LspCompletionItem[] Filter(
        IReadOnlyDictionary<string, LspCompletionItem> items,
        string prefix) =>
        items.Values
            .Where(item => item.Label.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .OrderBy(item => item.Label, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private static IEnumerable<LspCompletionItem> ParseFunctionParameters(string signature)
    {
        var openParenthesis = signature.IndexOf('(');
        if (openParenthesis < 0)
        {
            yield break;
        }

        var parameterStart = openParenthesis + 1;
        var bracketDepth = 0;
        for (var index = parameterStart; index <= signature.Length; index++)
        {
            var atEnd = index == signature.Length;
            var current = atEnd ? ')' : signature[index];
            if (current == '[')
            {
                bracketDepth++;
            }
            else if (current == ']')
            {
                bracketDepth--;
            }

            if ((current == ',' && bracketDepth == 0) || (current == ')' && bracketDepth == 0))
            {
                var declaration = signature[parameterStart..index].Trim();
                var variableMarker = declaration.LastIndexOf('$');
                if (variableMarker >= 0 && variableMarker + 1 < declaration.Length)
                {
                    var nameAndType = declaration[(variableMarker + 1)..].Trim();
                    var typeSeparator = nameAndType.IndexOf(':');
                    var name = typeSeparator < 0
                        ? nameAndType
                        : nameAndType[..typeSeparator].Trim();
                    var type = typeSeparator < 0
                        ? declaration[..variableMarker].Trim().Trim('[', ']')
                        : nameAndType[(typeSeparator + 1)..].Trim();
                    yield return new LspCompletionItem(
                        $"-{name}",
                        Kind: 5,
                        Detail: string.IsNullOrEmpty(type) ? "Function parameter" : $"${name}: {type}",
                        Documentation: $"Parameter of `{signature}`.");
                }

                parameterStart = index + 1;
                if (current == ')')
                {
                    yield break;
                }
            }
        }
    }

    private static bool TryGetCommandName(string text, LspPosition position, out string commandName)
    {
        commandName = string.Empty;
        if (!TryGetCursorOffset(text, position, out var lineStart, out var cursor))
        {
            return false;
        }

        var segmentStart = lineStart;
        for (var index = cursor - 1; index >= lineStart; index--)
        {
            if (text[index] is '|' or ';' or '{' or '}')
            {
                segmentStart = index + 1;
                break;
            }
        }

        while (segmentStart < cursor && char.IsWhiteSpace(text[segmentStart]))
        {
            segmentStart++;
        }

        var commandEnd = segmentStart;
        while (commandEnd < cursor && !char.IsWhiteSpace(text[commandEnd]))
        {
            commandEnd++;
        }

        if (commandEnd == segmentStart || commandEnd == cursor)
        {
            return false;
        }

        commandName = text[segmentStart..commandEnd];
        return true;
    }

    private static void Add(Dictionary<string, LspCompletionItem> items, LspCompletionItem item) =>
        items.TryAdd(item.Label, item);

    private static string GetPrefix(string text, LspPosition position)
    {
        if (!TryGetCursorOffset(text, position, out var lineStart, out var cursor))
        {
            return string.Empty;
        }
        var start = cursor;
        while (start > lineStart && IsCompletionCharacter(text[start - 1]))
        {
            start--;
        }

        return text[start..cursor];
    }

    private static bool TryGetCursorOffset(
        string text,
        LspPosition position,
        out int lineStart,
        out int cursor)
    {
        lineStart = 0;
        cursor = 0;
        if (position.Line < 0 || position.Character < 0)
        {
            return false;
        }

        for (var line = 0; line < position.Line; line++)
        {
            var newline = text.IndexOf('\n', lineStart);
            if (newline < 0)
            {
                return false;
            }

            lineStart = newline + 1;
        }

        var lineEnd = text.IndexOf('\n', lineStart);
        if (lineEnd < 0)
        {
            lineEnd = text.Length;
        }

        cursor = Math.Min(lineStart + position.Character, lineEnd);
        return true;
    }

    private static bool IsCompletionCharacter(char value) =>
        value == '$' || value == '_' || value == '-' || value == '?' || char.IsLetterOrDigit(value);

    private static int Compare(LspPosition left, LspPosition right)
    {
        var line = left.Line.CompareTo(right.Line);
        return line != 0 ? line : left.Character.CompareTo(right.Character);
    }
}
