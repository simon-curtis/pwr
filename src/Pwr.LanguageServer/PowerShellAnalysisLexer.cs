namespace Pwr.LanguageServer;

internal enum PowerShellAnalysisTokenKind
{
    Word,
    Variable,
    String,
    Number,
    NewLine,
    AtBrace,
    AtParenthesis,
    OpenBrace,
    CloseBrace,
    OpenParenthesis,
    CloseParenthesis,
    OpenBracket,
    CloseBracket,
    Dot,
    Comma,
    Semicolon,
    Pipe,
    Equals,
    ColonColon,
    Other,
}

internal readonly record struct PowerShellAnalysisToken(
    PowerShellAnalysisTokenKind Kind,
    int Start,
    int Length)
{
    public int End => Start + Length;
}

/// <summary>
/// Produces the lightweight token stream used by best-effort PowerShell semantic analysis.
/// Strings and comments are consumed atomically so syntax-looking text inside them is never parsed.
/// </summary>
internal static class PowerShellAnalysisLexer
{
    public static List<PowerShellAnalysisToken> Lex(string text)
    {
        var tokens = new List<PowerShellAnalysisToken>(Math.Max(16, text.Length / 5));
        for (var index = 0; index < text.Length;)
        {
            var start = index;
            var current = text[index];
            if (current is ' ' or '\t' or '\f' or '\v')
            {
                index++;
                continue;
            }

            if (current is '\r' or '\n')
            {
                index += current == '\r' && index + 1 < text.Length && text[index + 1] == '\n' ? 2 : 1;
                tokens.Add(new(PowerShellAnalysisTokenKind.NewLine, start, index - start));
                continue;
            }

            if (current == '#' && (index == 0 || text[index - 1] != '<'))
            {
                while (index < text.Length && text[index] is not ('\r' or '\n')) index++;
                continue;
            }

            if (current == '<' && index + 1 < text.Length && text[index + 1] == '#')
            {
                index += 2;
                while (index + 1 < text.Length && !(text[index] == '#' && text[index + 1] == '>')) index++;
                index = Math.Min(text.Length, index + 2);
                continue;
            }

            if (current is '\'' or '"')
            {
                index = ScanString(text, index, current);
                tokens.Add(new(PowerShellAnalysisTokenKind.String, start, index - start));
                continue;
            }

            if (current == '$')
            {
                index = ScanVariable(text, index);
                tokens.Add(new(PowerShellAnalysisTokenKind.Variable, start, index - start));
                continue;
            }

            if (char.IsDigit(current))
            {
                do index++; while (index < text.Length && char.IsDigit(text[index]));
                tokens.Add(new(PowerShellAnalysisTokenKind.Number, start, index - start));
                continue;
            }

            if (IsWordStart(current))
            {
                do index++; while (index < text.Length && IsWordPart(text[index]));
                tokens.Add(new(PowerShellAnalysisTokenKind.Word, start, index - start));
                continue;
            }

            if (current == '@' && index + 1 < text.Length && text[index + 1] == '{')
            {
                index += 2;
                tokens.Add(new(PowerShellAnalysisTokenKind.AtBrace, start, 2));
                continue;
            }

            if (current == '@' && index + 1 < text.Length && text[index + 1] == '(')
            {
                index += 2;
                tokens.Add(new(PowerShellAnalysisTokenKind.AtParenthesis, start, 2));
                continue;
            }

            if (current == ':' && index + 1 < text.Length && text[index + 1] == ':')
            {
                index += 2;
                tokens.Add(new(PowerShellAnalysisTokenKind.ColonColon, start, 2));
                continue;
            }

            index++;
            tokens.Add(new(current switch
            {
                '{' => PowerShellAnalysisTokenKind.OpenBrace,
                '}' => PowerShellAnalysisTokenKind.CloseBrace,
                '(' => PowerShellAnalysisTokenKind.OpenParenthesis,
                ')' => PowerShellAnalysisTokenKind.CloseParenthesis,
                '[' => PowerShellAnalysisTokenKind.OpenBracket,
                ']' => PowerShellAnalysisTokenKind.CloseBracket,
                '.' => PowerShellAnalysisTokenKind.Dot,
                ',' => PowerShellAnalysisTokenKind.Comma,
                ';' => PowerShellAnalysisTokenKind.Semicolon,
                '|' => PowerShellAnalysisTokenKind.Pipe,
                '=' => PowerShellAnalysisTokenKind.Equals,
                _ => PowerShellAnalysisTokenKind.Other,
            }, start, 1));
        }

        return tokens;
    }

    private static int ScanString(string text, int index, char quote)
    {
        index++;
        while (index < text.Length)
        {
            if (quote == '"' && text[index] == '`' && index + 1 < text.Length)
            {
                index += 2;
                continue;
            }

            if (text[index] != quote)
            {
                index++;
                continue;
            }

            if (index + 1 < text.Length && text[index + 1] == quote)
            {
                index += 2;
                continue;
            }

            return index + 1;
        }

        return index;
    }

    private static int ScanVariable(string text, int index)
    {
        index++;
        if (index < text.Length && text[index] == '{')
        {
            var close = text.IndexOf('}', index + 1);
            return close < 0 ? text.Length : close + 1;
        }

        while (index < text.Length && IsVariablePart(text[index])) index++;
        if (index < text.Length && text[index] == ':' && index + 1 < text.Length && IsVariablePart(text[index + 1]))
        {
            index++;
            while (index < text.Length && IsVariablePart(text[index])) index++;
        }

        return index;
    }

    private static bool IsWordStart(char value) => value is '_' or '\\' || char.IsLetter(value);

    private static bool IsWordPart(char value) =>
        value is '_' or '-' or '?' or '\\' or ':' || char.IsLetterOrDigit(value);

    private static bool IsVariablePart(char value) => value is '_' or '?' || char.IsLetterOrDigit(value);
}
