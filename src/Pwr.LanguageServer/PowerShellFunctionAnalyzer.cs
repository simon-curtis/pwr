using System.Text.RegularExpressions;
using System.Text;
using Pwr.Language.Semantics;
using Pwr.Language.Text;

namespace Pwr.LanguageServer;

internal static partial class PowerShellFunctionAnalyzer
{
    public static void AddOccurrences(SourceText source, List<SymbolOccurrence> occurrences)
    {
        try
        {
            AddOccurrencesCore(source, occurrences);
        }
        catch (RegexMatchTimeoutException)
        {
            // Semantic enrichment is best-effort; a pathological function must never take down the LSP.
        }
    }

    private static void AddOccurrencesCore(SourceText source, List<SymbolOccurrence> occurrences)
    {
        var text = source.GetText(new TextSpan(0, source.Length));
        foreach (Match function in FunctionHeaderRegex().Matches(text))
        {
            var openBrace = function.Index + function.Length - 1;
            var closeBrace = FindMatchingBrace(text, openBrace);
            if (closeBrace < 0)
            {
                continue;
            }

            AnalyzeFunction(source, text, function, openBrace, closeBrace, occurrences);
        }
    }

    private static void AnalyzeFunction(
        SourceText source,
        string text,
        Match function,
        int openBrace,
        int closeBrace,
        List<SymbolOccurrence> occurrences)
    {
        var body = text[(openBrace + 1)..closeBrace];
        var bodyOffset = openBrace + 1;
        var variables = new Dictionary<string, TypeSymbol>(StringComparer.OrdinalIgnoreCase);
        var parameterDisplay = new List<string>();

        var paramBlock = ParamBlockRegex().Match(body);
        if (paramBlock.Success)
        {
            foreach (Match parameter in TypedParameterRegex().Matches(paramBlock.Groups[1].Value))
            {
                var type = TypeSymbol.Lookup(parameter.Groups[1].Value) ?? TypeSymbol.Any;
                var name = parameter.Groups[2].Value;
                variables[name] = type;
                parameterDisplay.Add($"[{type.Name}]{name}");
            }
        }

        foreach (Match loop in ForeachKeysRegex().Matches(body))
        {
            variables[loop.Groups[1].Value] = TypeSymbol.Any;
        }

        AddScopedVariableOccurrences(source, text, bodyOffset, closeBrace, variables, occurrences);
        AddKnownMembers(source, text, body, bodyOffset, variables, occurrences);

        var returnType = InferReturnType(body, variables);
        var functionName = function.Groups[1];
        var signature = $"function {functionName.Value}({string.Join(", ", parameterDisplay)}): {returnType.Name}";
        occurrences.Add(DocumentAnalyzer.CreateRichOccurrence(
            functionName.Value,
            CreateUtf8Span(text, functionName.Index, functionName.Length),
            returnType.Name,
            "User-defined PowerShell function.",
            "Function",
            "script",
            signature,
            source));

        AddFunctionCallOccurrences(source, text, functionName.Value, functionName.Index, returnType, signature, occurrences);
    }

    private static void AddScopedVariableOccurrences(
        SourceText source,
        string text,
        int start,
        int end,
        Dictionary<string, TypeSymbol> variables,
        List<SymbolOccurrence> occurrences)
    {
        var inSingleQuote = false;
        var inDoubleQuote = false;
        var inComment = false;
        for (var position = start; position < end; position++)
        {
            var current = text[position];
            if (inComment)
            {
                if (current is '\r' or '\n') inComment = false;
                continue;
            }

            if (!inDoubleQuote && current == '\'') { inSingleQuote = !inSingleQuote; continue; }
            if (!inSingleQuote && current == '"') { inDoubleQuote = !inDoubleQuote; continue; }
            if (inSingleQuote || inDoubleQuote) continue;
            if (current == '#') { inComment = true; continue; }
            if (current != '$') continue;

            var tokenEnd = position + 1;
            while (tokenEnd < end && IsVariablePart(text[tokenEnd])) tokenEnd++;
            var name = text[position..tokenEnd];
            if (variables.TryGetValue(name, out var type))
            {
                occurrences.Add(DocumentAnalyzer.CreateOccurrence(
                    name,
                    CreateUtf8Span(text, position, tokenEnd - position),
                    type.Name,
                    description: null,
                    source));
            }

            position = tokenEnd - 1;
        }
    }

    private static void AddKnownMembers(
        SourceText source,
        string text,
        string body,
        int bodyOffset,
        Dictionary<string, TypeSymbol> variables,
        List<SymbolOccurrence> occurrences)
    {
        foreach (Match member in VariableMemberRegex().Matches(body))
        {
            var variable = member.Groups[1].Value;
            var name = member.Groups[2].Value;
            if (!variables.TryGetValue(variable, out var receiver)) continue;

            if (receiver == TypeSymbol.Hashtable && name.Equals("Keys", StringComparison.OrdinalIgnoreCase))
            {
                AddMemberOccurrence(".Keys", "ICollection", "Hashtable key collection.", "Property",
                    "hashtable", "Keys: ICollection", member.Groups[2], bodyOffset, text, source, occurrences);
            }
            else if (receiver == TypeSymbol.String && name.Equals("Replace", StringComparison.OrdinalIgnoreCase))
            {
                AddMemberOccurrence(".Replace", "string", "Returns a string with matching text replaced.", "Method",
                    "string", "string Replace(string oldValue, string newValue)", member.Groups[2], bodyOffset, text, source, occurrences);
            }
        }
    }

    private static void AddMemberOccurrence(
        string name,
        string type,
        string description,
        string kind,
        string module,
        string signature,
        Group member,
        int offset,
        string text,
        SourceText source,
        List<SymbolOccurrence> occurrences) => occurrences.Add(DocumentAnalyzer.CreateRichOccurrence(
            name,
            CreateUtf8Span(text, offset + member.Index - 1, member.Length + 1),
            type,
            description,
            kind,
            module,
            signature,
            source));

    private static TypeSymbol InferReturnType(string body, Dictionary<string, TypeSymbol> variables)
    {
        var match = ReturnVariableRegex().Match(body);
        return match.Success && variables.TryGetValue(match.Groups[1].Value, out var type) ? type : TypeSymbol.Any;
    }

    private static void AddFunctionCallOccurrences(
        SourceText source,
        string text,
        string name,
        int declarationIndex,
        TypeSymbol returnType,
        string signature,
        List<SymbolOccurrence> occurrences)
    {
        foreach (Match call in Regex.Matches(
            text,
            $@"(?im)(?<![\w-]){Regex.Escape(name)}(?![\w-])",
            RegexOptions.None,
            TimeSpan.FromMilliseconds(100)))
        {
            if (call.Index == declarationIndex) continue;
            occurrences.Add(DocumentAnalyzer.CreateRichOccurrence(
                name,
                CreateUtf8Span(text, call.Index, call.Length),
                returnType.Name,
                "Call to a user-defined PowerShell function.",
                "Function",
                "script",
                signature,
                source));
        }
    }

    private static int FindMatchingBrace(string text, int openBrace)
    {
        var depth = 1;
        var single = false;
        var doubleQuoted = false;
        for (var index = openBrace + 1; index < text.Length; index++)
        {
            var current = text[index];
            if (!doubleQuoted && current == '\'') { single = !single; continue; }
            if (!single && current == '"') { doubleQuoted = !doubleQuoted; continue; }
            if (single || doubleQuoted) continue;
            if (current == '{') depth++;
            else if (current == '}' && --depth == 0) return index;
        }

        return -1;
    }

    private static bool IsVariablePart(char value) => value is '_' or '?' || char.IsLetterOrDigit(value);

    private static TextSpan CreateUtf8Span(string text, int start, int length)
    {
        var byteStart = Encoding.UTF8.GetByteCount(text.AsSpan(0, start));
        var byteLength = Encoding.UTF8.GetByteCount(text.AsSpan(start, length));
        return new TextSpan(byteStart, byteLength);
    }

    [GeneratedRegex(@"(?im)\bfunction\s+([\w-]+)\s*\{", RegexOptions.None, 100)]
    private static partial Regex FunctionHeaderRegex();

    [GeneratedRegex(@"(?is)\bparam\s*\((.*?)\)", RegexOptions.None, 100)]
    private static partial Regex ParamBlockRegex();

    [GeneratedRegex(@"(?i)\[([\w.]+)\]\s*(\$[\w?]+)", RegexOptions.None, 100)]
    private static partial Regex TypedParameterRegex();

    [GeneratedRegex(@"(?i)\bforeach\s*\(\s*(\$[\w?]+)\s+in\s+(\$[\w?]+)\.Keys\s*\)", RegexOptions.None, 100)]
    private static partial Regex ForeachKeysRegex();

    [GeneratedRegex(@"(?i)(\$[\w?]+)\.([\w]+)", RegexOptions.None, 100)]
    private static partial Regex VariableMemberRegex();

    [GeneratedRegex(@"(?im)\breturn\s+(\$[\w?]+)", RegexOptions.None, 100)]
    private static partial Regex ReturnVariableRegex();
}
