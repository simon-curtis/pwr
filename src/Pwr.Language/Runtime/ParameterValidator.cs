using System.Collections;
using System.Globalization;
using System.Text.RegularExpressions;
using Pwr.Language.Semantics;

namespace Pwr.Language.Runtime;

internal static class ParameterValidator
{
    private static readonly TimeSpan PatternTimeout = TimeSpan.FromSeconds(1);

    public static void ValidateDefinitions(
        IReadOnlyList<ParameterValidationMetadata> validations,
        string parameterName,
        string argumentName)
    {
        foreach (var validation in validations)
        {
            var count = validation.Arguments.Count;
            var validCount = validation.Kind switch
            {
                ParameterValidationKind.NotNull or ParameterValidationKind.NotNullOrEmpty => count == 0,
                ParameterValidationKind.Range or ParameterValidationKind.Length or
                    ParameterValidationKind.Count => count == 2,
                ParameterValidationKind.Pattern => count == 1,
                ParameterValidationKind.Set => count >= 1,
                _ => false,
            };
            if (!validCount)
            {
                throw new ArgumentException(
                    $"Parameter '{parameterName}' has invalid {GetDisplayName(validation.Kind)} metadata.",
                    argumentName);
            }
            if (validation.Kind is ParameterValidationKind.Length or ParameterValidationKind.Count &&
                (!TryGetBound(validation.Arguments[0], out var minimum) ||
                 !TryGetBound(validation.Arguments[1], out var maximum) || minimum > maximum))
            {
                throw new ArgumentException(
                    $"Parameter '{parameterName}' has invalid {GetDisplayName(validation.Kind)} bounds.",
                    argumentName);
            }
            if (validation.Kind == ParameterValidationKind.Range &&
                (validation.Arguments[0] is null || validation.Arguments[1] is null ||
                 Compare(validation.Arguments[0]!, validation.Arguments[1]) > 0))
            {
                throw new ArgumentException(
                    $"Parameter '{parameterName}' has invalid ValidateRange bounds.", argumentName);
            }
            if (validation.Kind == ParameterValidationKind.Pattern)
            {
                if (validation.Arguments[0] is not string pattern)
                {
                    throw new ArgumentException(
                        $"Parameter '{parameterName}' has a non-string ValidatePattern value.", argumentName);
                }
                try
                {
                    _ = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, PatternTimeout);
                }
                catch (ArgumentException exception)
                {
                    throw new ArgumentException(
                        $"Parameter '{parameterName}' has an invalid ValidatePattern expression.",
                        argumentName,
                        exception);
                }
            }
        }
    }

    public static bool TryValidate(
        string ownerKind,
        string ownerName,
        string parameterName,
        object? value,
        IReadOnlyList<ParameterValidationMetadata> validations,
        out string? error)
    {
        if (validations.Count == 0)
        {
            error = null;
            return true;
        }
        foreach (var validation in validations)
        {
            if (IsValid(value, validation)) continue;
            error = $"Cannot validate argument on parameter '{parameterName}'. " +
                $"Validation '{GetDisplayName(validation.Kind)}' failed for value '{Format(value)}' " +
                $"in {ownerKind} '{ownerName}'.";
            return false;
        }
        error = null;
        return true;
    }

    private static bool IsValid(object? value, ParameterValidationMetadata validation)
    {
        if (validation.Kind == ParameterValidationKind.Count)
        {
            var count = GetCount(value);
            return count >= Convert.ToInt32(validation.Arguments[0], CultureInfo.InvariantCulture) &&
                count <= Convert.ToInt32(validation.Arguments[1], CultureInfo.InvariantCulture);
        }
        if (validation.Kind == ParameterValidationKind.NotNull)
        {
            if (value is null) return false;
            if (value is string || value is not IEnumerable sequence) return true;
            foreach (var item in sequence)
            {
                if (item is null) return false;
            }
            return true;
        }
        if (validation.Kind == ParameterValidationKind.NotNullOrEmpty)
        {
            if (value is null) return false;
            if (value is string text) return text.Length != 0;
            if (value is ICollection collection && collection.Count == 0) return false;
            if (value is IEnumerable sequence)
            {
                var hasItem = false;
                foreach (var item in sequence)
                {
                    hasItem = true;
                    if (item is null or "") return false;
                }
                return hasItem;
            }
            return true;
        }

        if (value is string || value is not IEnumerable values) return IsScalarValid(value, validation);
        foreach (var item in values)
        {
            if (!IsScalarValid(item, validation)) return false;
        }
        return true;
    }

    private static bool IsScalarValid(object? value, ParameterValidationMetadata validation) => validation.Kind switch
    {
        ParameterValidationKind.Range => value is not null &&
            Compare(value, validation.Arguments[0]) >= 0 && Compare(value, validation.Arguments[1]) <= 0,
        ParameterValidationKind.Set => IsInSet(value, validation.Arguments),
        ParameterValidationKind.Pattern => value is not null && MatchesPattern(
            Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty,
            validation.Arguments[0] as string ?? string.Empty),
        ParameterValidationKind.Length => GetLength(value) is var length &&
            length >= Convert.ToInt32(validation.Arguments[0], CultureInfo.InvariantCulture) &&
            length <= Convert.ToInt32(validation.Arguments[1], CultureInfo.InvariantCulture),
        _ => true,
    };

    private static bool IsInSet(object? value, IReadOnlyList<object?> candidates)
    {
        for (var index = 0; index < candidates.Count; index++)
        {
            if (AreEqual(value, candidates[index])) return true;
        }
        return false;
    }

    private static int GetCount(object? value) => value switch
    {
        null => 0,
        string => 1,
        ICollection collection => collection.Count,
        IEnumerable sequence => Count(sequence),
        _ => 1,
    };

    private static int Count(IEnumerable sequence)
    {
        var count = 0;
        foreach (var _ in sequence) count++;
        return count;
    }

    private static int GetLength(object? value) => value switch
    {
        string text => text.Length,
        Array array => array.Length,
        ICollection collection => collection.Count,
        null => 0,
        _ => (Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty).Length,
    };

    private static bool MatchesPattern(string value, string pattern)
    {
        try
        {
            return Regex.IsMatch(
                value,
                pattern,
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
                PatternTimeout);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    private static bool TryGetBound(object? value, out int result)
    {
        try
        {
            result = Convert.ToInt32(value, CultureInfo.InvariantCulture);
            return result >= 0;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidCastException or
            FormatException or OverflowException)
        {
            result = 0;
            return false;
        }
    }

    private static int Compare(object value, object? boundary)
    {
        try
        {
            var converted = Convert.ChangeType(boundary, value.GetType(), CultureInfo.InvariantCulture);
            return value is IComparable comparable ? comparable.CompareTo(converted) : -1;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidCastException or
            FormatException or OverflowException)
        {
            return string.Compare(
                Convert.ToString(value, CultureInfo.InvariantCulture),
                Convert.ToString(boundary, CultureInfo.InvariantCulture),
                StringComparison.OrdinalIgnoreCase);
        }
    }

    private static bool AreEqual(object? value, object? candidate)
    {
        if (value is string text)
        {
            return string.Equals(text, Convert.ToString(candidate, CultureInfo.InvariantCulture),
                StringComparison.OrdinalIgnoreCase);
        }
        if (value is null) return candidate is null;
        try
        {
            var converted = Convert.ChangeType(candidate, value.GetType(), CultureInfo.InvariantCulture);
            return Equals(value, converted);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidCastException or
            FormatException or OverflowException)
        {
            return Equals(value, candidate);
        }
    }

    private static string GetDisplayName(ParameterValidationKind kind) => kind switch
    {
        ParameterValidationKind.NotNull => "ValidateNotNull",
        ParameterValidationKind.NotNullOrEmpty => "ValidateNotNullOrEmpty",
        ParameterValidationKind.Range => "ValidateRange",
        ParameterValidationKind.Set => "ValidateSet",
        ParameterValidationKind.Pattern => "ValidatePattern",
        ParameterValidationKind.Length => "ValidateLength",
        ParameterValidationKind.Count => "ValidateCount",
        _ => kind.ToString(),
    };

    private static string Format(object? value) =>
        Convert.ToString(value, CultureInfo.InvariantCulture) ?? "$null";
}
