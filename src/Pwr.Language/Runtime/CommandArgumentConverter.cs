using System.Collections;
using System.Globalization;
using System.Reflection;
using Pwr.Language.Semantics;

namespace Pwr.Language.Runtime;

internal static class CommandArgumentConverter
{
    public static bool TryBind(
        RuntimeCommand command,
        IReadOnlyList<object?> arguments,
        IReadOnlyList<string?> parameterNames,
        out object?[] convertedArguments,
        out Dictionary<string, object?> boundParameters,
        out string? error)
    {
        convertedArguments = arguments.ToArray();
        boundParameters = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < convertedArguments.Length && index < parameterNames.Count; index++)
        {
            if (parameterNames[index] is not { } parameterName) continue;
            var parameter = command.Parameters.FirstOrDefault(candidate =>
                candidate.Name.Equals(parameterName, StringComparison.OrdinalIgnoreCase));
            if (parameter is null) continue;
            try
            {
                convertedArguments[index] = ConvertValue(convertedArguments[index], parameter.Type.ClrType);
                boundParameters[parameter.Name] = convertedArguments[index];
            }
            catch (Exception exception) when (IsConversionFailure(exception))
            {
                error = string.Create(
                    CultureInfo.InvariantCulture,
                    $"Cannot bind parameter '{parameter.Name}' for command '{command.Name}'. " +
                    $"Cannot convert value '{FormatValue(arguments[index])}' to type '{parameter.Type.Name}'.");
                return false;
            }
        }
        error = null;
        return true;
    }

    private static object? ConvertValue(object? value, Type targetType)
    {
        var nullableType = Nullable.GetUnderlyingType(targetType);
        if (nullableType is not null)
        {
            if (value is null) return null;
            targetType = nullableType;
        }
        if (targetType == typeof(object) || value is not null && targetType.IsInstanceOfType(value)) return value;
        if (value is null) return targetType.IsValueType ? Activator.CreateInstance(targetType) : null;
        if (targetType == typeof(string)) return Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
        if (targetType == typeof(bool)) return ConvertToBoolean(value);
        if (targetType.IsArray) return ConvertToArray(value, targetType.GetElementType()!);
        if (targetType.IsEnum)
        {
            return value is string text
                ? Enum.Parse(targetType, text, ignoreCase: true)
                : Enum.ToObject(targetType, Convert.ChangeType(
                    value, Enum.GetUnderlyingType(targetType), CultureInfo.InvariantCulture)!);
        }

        try
        {
            return Convert.ChangeType(value, targetType, CultureInfo.InvariantCulture);
        }
        catch (InvalidCastException) when (value is string text)
        {
            var constructor = targetType.GetConstructor(
                BindingFlags.Public | BindingFlags.Instance,
                binder: null,
                [typeof(string)],
                modifiers: null);
            if (constructor is null) throw;
            return constructor.Invoke([text]);
        }
    }

    private static bool ConvertToBoolean(object? value) => value switch
    {
        null => false,
        bool boolean => boolean,
        string text => text.Length != 0,
        sbyte number => number != 0,
        byte number => number != 0,
        short number => number != 0,
        ushort number => number != 0,
        int number => number != 0,
        uint number => number != 0,
        long number => number != 0,
        ulong number => number != 0,
        float number => number != 0,
        double number => number != 0,
        decimal number => number != 0,
        ICollection collection => collection.Count switch
        {
            0 => false,
            1 => ConvertToBoolean(collection.Cast<object?>().Single()),
            _ => true,
        },
        _ => true,
    };

    private static Array ConvertToArray(object value, Type elementType)
    {
        var values = value is IEnumerable enumerable and not string
            ? enumerable.Cast<object?>().ToArray()
            : [value];
        var result = Array.CreateInstance(elementType, values.Length);
        for (var index = 0; index < values.Length; index++)
        {
            result.SetValue(ConvertValue(values[index], elementType), index);
        }
        return result;
    }

    private static bool IsConversionFailure(Exception exception) => exception is
        ArgumentException or
        FormatException or
        InvalidCastException or
        OverflowException or
        TargetInvocationException;

    private static string FormatValue(object? value) => value switch
    {
        null => "$null",
        string text => text,
        IEnumerable enumerable => string.Join(", ", enumerable.Cast<object?>().Select(FormatValue)),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty,
    };
}
