using System.Text.RegularExpressions;

namespace Pwr.Language.Runtime.Providers;

/// <summary>PowerShell wildcard syntax shared by provider paths and names.</summary>
internal static class ProviderWildcard
{
    public static bool ContainsPattern(string pattern)
    {
        for (var index = 0; index < pattern.Length; index++)
        {
            if (pattern[index] == '`') { index++; continue; }
            if (pattern[index] is '*' or '?' or '[') return true;
        }
        return false;
    }

    public static string Unescape(string pattern)
    {
        var result = new System.Text.StringBuilder(pattern.Length);
        for (var index = 0; index < pattern.Length; index++)
        {
            if (pattern[index] == '`' && index + 1 < pattern.Length) index++;
            result.Append(pattern[index]);
        }
        return result.ToString();
    }

    public static Func<string, bool> Compile(string pattern, bool ignoreCase, bool fileSystem = false)
    {
        var expression = new System.Text.StringBuilder("\\A");
        for (var index = 0; index < pattern.Length; index++)
        {
            var character = pattern[index];
            if (character == '`' && index + 1 < pattern.Length)
                expression.Append(Regex.Escape(pattern[++index].ToString()));
            else if (character == '*') expression.Append(".*");
            else if (character == '?') expression.Append(fileSystem ? ".?" : ".");
            else if (character == '[')
            {
                var end = index + 1;
                for (; end < pattern.Length; end++)
                {
                    if (pattern[end] == '`' && end + 1 < pattern.Length) { end++; continue; }
                    if (pattern[end] == ']') break;
                }
                if (end >= pattern.Length || end == index + 1)
                    throw ProviderSession.Error("InvalidWildcardPattern", ProviderErrorCategory.InvalidPath,
                        $"Wildcard pattern '{pattern}' has an invalid character set.", pattern);
                expression.Append('[');
                for (var cursor = index + 1; cursor < end; cursor++)
                {
                    var member = pattern[cursor];
                    if (member == '`' && cursor + 1 < end)
                    {
                        member = pattern[++cursor];
                        expression.Append(member is '-' or ']' ? "\\" + member : Regex.Escape(member.ToString()));
                    }
                    else if (member is '\\' or '^' or '[') expression.Append('\\').Append(member);
                    else expression.Append(member);
                }
                expression.Append(']');
                index = end;
            }
            else expression.Append(Regex.Escape(character.ToString()));
        }
        expression.Append("\\z");
        try
        {
            var options = RegexOptions.CultureInvariant | RegexOptions.Singleline | RegexOptions.NonBacktracking;
            if (ignoreCase) options |= RegexOptions.IgnoreCase;
            var regex = new Regex(expression.ToString(), options, TimeSpan.FromSeconds(1));
            return regex.IsMatch;
        }
        catch (ArgumentException exception)
        {
            throw ProviderSession.Error("InvalidWildcardPattern", ProviderErrorCategory.InvalidPath,
                exception.Message, pattern, exception);
        }
    }
}
