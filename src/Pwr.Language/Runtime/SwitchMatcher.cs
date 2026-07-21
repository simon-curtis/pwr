using System.Collections;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Pwr.Language.Runtime;

internal readonly record struct SwitchMatchOptions(
    bool Regex,
    bool Wildcard,
    bool CaseSensitive);

internal static class SwitchMatcher
{
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromSeconds(1);

    public static bool TryGetOptions(
        IReadOnlyList<string> parameters,
        out SwitchMatchOptions options,
        out string? unsupportedParameter)
    {
        var regex = false;
        var wildcard = false;
        var caseSensitive = false;
        foreach (var parameter in parameters)
        {
            var name = parameter.TrimStart('-');
            if (name.Length == 0)
            {
                options = default;
                unsupportedParameter = parameter;
                return false;
            }
            if ("Regex".StartsWith(name, StringComparison.OrdinalIgnoreCase)) regex = true;
            else if ("Wildcard".StartsWith(name, StringComparison.OrdinalIgnoreCase)) wildcard = true;
            else if ("CaseSensitive".StartsWith(name, StringComparison.OrdinalIgnoreCase)) caseSensitive = true;
            else if (!"Exact".StartsWith(name, StringComparison.OrdinalIgnoreCase))
            {
                options = default;
                unsupportedParameter = parameter;
                return false;
            }
        }
        if (regex && wildcard)
        {
            options = default;
            unsupportedParameter = "-Regex with -Wildcard";
            return false;
        }
        options = new SwitchMatchOptions(regex, wildcard, caseSensitive);
        unsupportedParameter = null;
        return true;
    }

    public static bool IsMatch(object? value, object? label, SwitchMatchOptions options)
    {
        if (label is Delegate predicate) return IsTrue(predicate.DynamicInvoke());
        var text = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
        var pattern = Convert.ToString(label, CultureInfo.InvariantCulture) ?? string.Empty;
        if (options.Regex)
        {
            return Regex.IsMatch(text, pattern, GetRegexOptions(options), MatchTimeout);
        }
        if (options.Wildcard)
        {
            var regex = $"^{Regex.Escape(pattern)
                .Replace("\\*", ".*", StringComparison.Ordinal)
                .Replace("\\?", ".", StringComparison.Ordinal)}$";
            return Regex.IsMatch(text, regex, GetRegexOptions(options), MatchTimeout);
        }
        return string.Equals(text, pattern, options.CaseSensitive
            ? StringComparison.Ordinal
            : StringComparison.OrdinalIgnoreCase);
    }

    public static IEnumerator GetInputEnumerator(object? value) => value switch
    {
        PipelineStream stream => stream.Values.GetEnumerator(),
        string => new object?[] { value }.GetEnumerator(),
        IEnumerable enumerable => enumerable.GetEnumerator(),
        _ => new object?[] { value }.GetEnumerator(),
    };

    private static RegexOptions GetRegexOptions(SwitchMatchOptions options) =>
        RegexOptions.CultureInvariant |
        (options.CaseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase);

    private static bool IsTrue(object? value) => value switch
    {
        null => false,
        bool boolean => boolean,
        string text => text.Length != 0,
        _ => true,
    };
}
