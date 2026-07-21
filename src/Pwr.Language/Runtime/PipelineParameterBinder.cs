using System.Collections;
using System.ComponentModel;
using System.Reflection;
using Pwr.Language.Semantics;

namespace Pwr.Language.Runtime;

internal sealed record RuntimeParameterMetadata(
    string Name,
    TypeSymbol Type,
    int Position,
    bool Mandatory,
    IReadOnlyList<string> Aliases,
    IReadOnlyList<ParameterSetMetadata> ParameterSets,
    bool ValueFromPipeline,
    bool ValueFromPipelineByPropertyName,
    IReadOnlyList<ParameterValidationMetadata> Validations,
    CommandParameterDefault? DefaultValue = null)
{
    public bool AcceptsPipelineInput =>
        ValueFromPipeline || ValueFromPipelineByPropertyName || ParameterSets.Any(parameterSet =>
            parameterSet.ValueFromPipeline || parameterSet.ValueFromPipelineByPropertyName);
}

internal sealed class RuntimeParameterBindingTable
{
    public RuntimeParameterBindingTable(
        IReadOnlyList<RuntimeParameterMetadata> parameters,
        string? defaultParameterSetName)
    {
        Parameters = parameters;
        DefaultParameterSetName = defaultParameterSetName;
        ParameterSets = parameters.Select(parameter => parameter.ParameterSets).ToArray();
        MandatoryParameters = parameters.Select(parameter => parameter.Mandatory).ToArray();
        ParameterSetNames = ParameterSetResolver.GetSetNames(ParameterSets, defaultParameterSetName);
        AcceptsPipelineInput = parameters.Any(parameter => parameter.AcceptsPipelineInput);
    }

    public IReadOnlyList<RuntimeParameterMetadata> Parameters { get; }

    public IReadOnlyList<IReadOnlyList<ParameterSetMetadata>> ParameterSets { get; }

    public IReadOnlyList<bool> MandatoryParameters { get; }

    public IReadOnlyList<string> ParameterSetNames { get; }

    public string? DefaultParameterSetName { get; }

    public bool AcceptsPipelineInput { get; }
}

internal static class PipelineParameterBinder
{
    public static bool TryBind(
        string ownerKind,
        string ownerName,
        RuntimeParameterBindingTable bindingTable,
        IReadOnlyList<object?> explicitArguments,
        IReadOnlyList<string?> explicitParameterNames,
        bool hasPipelineInput,
        object? pipelineValue,
        out object?[] arguments,
        out string?[] parameterNames,
        out string? selectedParameterSetName,
        out string? error)
    {
        var parameters = bindingTable.Parameters;
        var parameterSetNames = bindingTable.ParameterSetNames;
        var values = new object?[parameters.Count];
        var supplied = new bool[parameters.Count];
        var orderedValues = new List<object?>(explicitArguments.Count + parameters.Count);
        var orderedNames = new List<string?>(explicitArguments.Count + parameters.Count);
        var nextPosition = 0;
        for (var argumentIndex = 0; argumentIndex < explicitArguments.Count; argumentIndex++)
        {
            var suppliedName = argumentIndex < explicitParameterNames.Count
                ? explicitParameterNames[argumentIndex]
                : null;
            var parameterIndex = suppliedName is null
                ? FindPositionalParameter(parameters, nextPosition++, supplied)
                : FindParameter(parameters, suppliedName);
            if (parameterIndex < 0)
            {
                arguments = [];
                parameterNames = [];
                selectedParameterSetName = null;
                error = suppliedName is null
                    ? $"{Capitalize(ownerKind)} '{ownerName}' received too many positional arguments."
                    : parameterIndex == -2
                        ? $"Parameter name '{suppliedName}' is ambiguous for {ownerKind} '{ownerName}'."
                        : $"{Capitalize(ownerKind)} '{ownerName}' has no parameter named '{suppliedName}'.";
                return false;
            }
            if (supplied[parameterIndex])
            {
                arguments = [];
                parameterNames = [];
                selectedParameterSetName = null;
                error = $"Parameter '{parameters[parameterIndex].Name}' is specified more than once.";
                return false;
            }
            if (!PowerShellValueConverter.TryConvert(
                explicitArguments[argumentIndex], parameters[parameterIndex].Type, out var converted))
            {
                arguments = [];
                parameterNames = [];
                selectedParameterSetName = null;
                error = PowerShellValueConverter.CreateBindingError(
                    ownerKind,
                    ownerName,
                    parameters[parameterIndex].Name,
                    explicitArguments[argumentIndex],
                    parameters[parameterIndex].Type);
                return false;
            }
            supplied[parameterIndex] = true;
            values[parameterIndex] = converted;
            orderedValues.Add(converted);
            orderedNames.Add(parameters[parameterIndex].Name);
        }

        Span<bool> candidates = parameterSetNames.Count <= 128
            ? stackalloc bool[parameterSetNames.Count]
            : new bool[parameterSetNames.Count];
        candidates.Fill(true);
        for (var parameterIndex = 0; parameterIndex < parameters.Count; parameterIndex++)
        {
            if (supplied[parameterIndex])
            {
                RestrictToMembership(parameters[parameterIndex], parameterSetNames, candidates);
            }
        }

        var conversionErrors = new string?[parameters.Count];
        if (hasPipelineInput)
        {
            BindPhase(
                pipelineValue,
                byPropertyName: false,
                exactTypeOnly: true,
                ownerKind,
                ownerName,
                parameters,
                parameterSetNames,
                candidates,
                values,
                supplied,
                conversionErrors);
            BindPhase(
                pipelineValue,
                byPropertyName: true,
                exactTypeOnly: true,
                ownerKind,
                ownerName,
                parameters,
                parameterSetNames,
                candidates,
                values,
                supplied,
                conversionErrors);
            BindPhase(
                pipelineValue,
                byPropertyName: false,
                exactTypeOnly: false,
                ownerKind,
                ownerName,
                parameters,
                parameterSetNames,
                candidates,
                values,
                supplied,
                conversionErrors);
            BindPhase(
                pipelineValue,
                byPropertyName: true,
                exactTypeOnly: false,
                ownerKind,
                ownerName,
                parameters,
                parameterSetNames,
                candidates,
                values,
                supplied,
                conversionErrors);
        }

        var resolution = ParameterSetResolver.Resolve(
            parameterSetNames,
            bindingTable.ParameterSets,
            bindingTable.MandatoryParameters,
            supplied,
            bindingTable.DefaultParameterSetName,
            candidates,
            out selectedParameterSetName);
        if (resolution is ParameterSetResolution.Ambiguous or ParameterSetResolution.NoMatch)
        {
            arguments = [];
            parameterNames = [];
            error = resolution == ParameterSetResolution.NoMatch
                ? $"Arguments do not match any parameter set for {ownerKind} '{ownerName}'."
                : $"Parameter set cannot be resolved for {ownerKind} '{ownerName}' using the specified arguments.";
            return false;
        }

        for (var parameterIndex = 0; parameterIndex < parameters.Count; parameterIndex++)
        {
            if (supplied[parameterIndex] || conversionErrors[parameterIndex] is null ||
                !AcceptsPipelineInput(parameters[parameterIndex], selectedParameterSetName))
            {
                continue;
            }
            arguments = [];
            parameterNames = [];
            error = conversionErrors[parameterIndex];
            return false;
        }

        for (var parameterIndex = 0; parameterIndex < parameters.Count; parameterIndex++)
        {
            if (!supplied[parameterIndex]) continue;
            if (!ParameterValidator.TryValidate(
                ownerKind,
                ownerName,
                parameters[parameterIndex].Name,
                values[parameterIndex],
                parameters[parameterIndex].Validations,
                out error))
            {
                arguments = [];
                parameterNames = [];
                return false;
            }
        }

        for (var parameterIndex = 0; parameterIndex < parameters.Count; parameterIndex++)
        {
            if (!ParameterSetResolver.IsMandatory(
                parameterIndex,
                selectedParameterSetName,
                bindingTable.ParameterSets,
                bindingTable.MandatoryParameters) ||
                supplied[parameterIndex])
            {
                continue;
            }
            arguments = [];
            parameterNames = [];
            error = $"Missing mandatory parameter '{parameters[parameterIndex].Name}' " +
                $"for {ownerKind} '{ownerName}'.";
            return false;
        }

        for (var parameterIndex = 0; parameterIndex < parameters.Count; parameterIndex++)
        {
            if (supplied[parameterIndex] || parameters[parameterIndex].DefaultValue is not { } defaultValue)
            {
                continue;
            }
            if (!PowerShellValueConverter.TryConvert(
                defaultValue.Value, parameters[parameterIndex].Type, out var converted))
            {
                arguments = [];
                parameterNames = [];
                error = PowerShellValueConverter.CreateBindingError(
                    ownerKind,
                    ownerName,
                    parameters[parameterIndex].Name,
                    defaultValue.Value,
                    parameters[parameterIndex].Type);
                return false;
            }
            values[parameterIndex] = converted;
            supplied[parameterIndex] = true;
        }

        for (var parameterIndex = 0; parameterIndex < parameters.Count; parameterIndex++)
        {
            if (!supplied[parameterIndex] || orderedNames.Contains(
                parameters[parameterIndex].Name, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }
            orderedValues.Add(values[parameterIndex]);
            orderedNames.Add(parameters[parameterIndex].Name);
        }
        arguments = orderedValues.ToArray();
        parameterNames = orderedNames.ToArray();
        error = null;
        return true;
    }

    private static void BindPhase(
        object? pipelineValue,
        bool byPropertyName,
        bool exactTypeOnly,
        string ownerKind,
        string ownerName,
        IReadOnlyList<RuntimeParameterMetadata> parameters,
        IReadOnlyList<string> parameterSetNames,
        Span<bool> candidates,
        object?[] values,
        bool[] supplied,
        string?[] conversionErrors)
    {
        for (var parameterIndex = 0; parameterIndex < parameters.Count; parameterIndex++)
        {
            if (supplied[parameterIndex] || !AcceptsPipelineInput(
                parameters[parameterIndex], byPropertyName, parameterSetNames, candidates))
            {
                continue;
            }
            object? sourceValue;
            if (byPropertyName)
            {
                if (!TryGetPropertyValue(pipelineValue, parameters[parameterIndex], out sourceValue)) continue;
            }
            else
            {
                sourceValue = pipelineValue;
            }
            if (exactTypeOnly != IsExactTypeMatch(sourceValue, parameters[parameterIndex].Type)) continue;
            if (!PowerShellValueConverter.TryConvert(sourceValue, parameters[parameterIndex].Type, out var converted))
            {
                if (!exactTypeOnly)
                {
                    conversionErrors[parameterIndex] = PowerShellValueConverter.CreateBindingError(
                        ownerKind,
                        ownerName,
                        parameters[parameterIndex].Name,
                        sourceValue,
                        parameters[parameterIndex].Type);
                }
                continue;
            }
            supplied[parameterIndex] = true;
            values[parameterIndex] = converted;
            RestrictToPipelineBinding(
                parameters[parameterIndex], byPropertyName, parameterSetNames, candidates);
        }
    }

    private static bool AcceptsPipelineInput(
        RuntimeParameterMetadata parameter,
        bool byPropertyName,
        IReadOnlyList<string> parameterSetNames,
        ReadOnlySpan<bool> candidates)
    {
        if (byPropertyName ? parameter.ValueFromPipelineByPropertyName : parameter.ValueFromPipeline)
        {
            return true;
        }
        for (var setIndex = 0; setIndex < parameterSetNames.Count; setIndex++)
        {
            if (!candidates[setIndex]) continue;
            foreach (var parameterSet in parameter.ParameterSets)
            {
                if (parameterSet.Name.Equals(parameterSetNames[setIndex], StringComparison.OrdinalIgnoreCase) &&
                    (byPropertyName
                        ? parameterSet.ValueFromPipelineByPropertyName
                        : parameterSet.ValueFromPipeline))
                {
                    return true;
                }
            }
        }
        return false;
    }

    private static bool AcceptsPipelineInput(
        RuntimeParameterMetadata parameter,
        string? selectedParameterSetName)
    {
        if (parameter.ValueFromPipeline || parameter.ValueFromPipelineByPropertyName) return true;
        if (selectedParameterSetName is null) return false;
        foreach (var parameterSet in parameter.ParameterSets)
        {
            if (parameterSet.Name.Equals(selectedParameterSetName, StringComparison.OrdinalIgnoreCase) &&
                (parameterSet.ValueFromPipeline || parameterSet.ValueFromPipelineByPropertyName))
            {
                return true;
            }
        }
        return false;
    }

    private static void RestrictToMembership(
        RuntimeParameterMetadata parameter,
        IReadOnlyList<string> parameterSetNames,
        Span<bool> candidates)
    {
        if (parameter.ParameterSets.Count == 0) return;
        for (var setIndex = 0; setIndex < parameterSetNames.Count; setIndex++)
        {
            if (!candidates[setIndex]) continue;
            var accepted = false;
            foreach (var parameterSet in parameter.ParameterSets)
            {
                if (!parameterSet.Name.Equals(
                    parameterSetNames[setIndex], StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                accepted = true;
                break;
            }
            candidates[setIndex] = accepted;
        }
    }

    private static void RestrictToPipelineBinding(
        RuntimeParameterMetadata parameter,
        bool byPropertyName,
        IReadOnlyList<string> parameterSetNames,
        Span<bool> candidates)
    {
        if (byPropertyName ? parameter.ValueFromPipelineByPropertyName : parameter.ValueFromPipeline) return;
        for (var setIndex = 0; setIndex < parameterSetNames.Count; setIndex++)
        {
            if (!candidates[setIndex]) continue;
            var accepted = false;
            foreach (var parameterSet in parameter.ParameterSets)
            {
                if (!parameterSet.Name.Equals(parameterSetNames[setIndex], StringComparison.OrdinalIgnoreCase)) continue;
                accepted = byPropertyName
                    ? parameterSet.ValueFromPipelineByPropertyName
                    : parameterSet.ValueFromPipeline;
                if (accepted) break;
            }
            candidates[setIndex] = accepted;
        }
    }

    private static bool TryGetPropertyValue(
        object? value,
        RuntimeParameterMetadata parameter,
        out object? propertyValue)
    {
        foreach (var name in GetBindingNames(parameter))
        {
            if (TryGetPropertyValue(value, name, out propertyValue)) return true;
        }
        propertyValue = null;
        return false;
    }

    private static bool TryGetPropertyValue(object? value, string name, out object? propertyValue)
    {
        if (value is IDictionary dictionary)
        {
            foreach (DictionaryEntry entry in dictionary)
            {
                if (!string.Equals(
                    Convert.ToString(entry.Key, System.Globalization.CultureInfo.InvariantCulture),
                    name,
                    StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                propertyValue = entry.Value;
                return true;
            }
        }
        if (value is ICustomTypeDescriptor descriptor)
        {
            foreach (PropertyDescriptor property in descriptor.GetProperties())
            {
                if (!property.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
                propertyValue = property.GetValue(value);
                return true;
            }
        }
        if (value is not null)
        {
            var property = value.GetType().GetProperty(
                name,
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.IgnoreCase);
            if (property is not null && property.GetIndexParameters().Length == 0)
            {
                propertyValue = property.GetValue(value);
                return true;
            }
        }
        propertyValue = null;
        return false;
    }

    private static bool IsExactTypeMatch(object? value, TypeSymbol targetType)
    {
        if (value is null)
        {
            return !targetType.ClrType.IsValueType || Nullable.GetUnderlyingType(targetType.ClrType) is not null;
        }
        return targetType == TypeSymbol.Any || targetType.ClrType == typeof(object) ||
            targetType.ClrType.IsInstanceOfType(value);
    }

    private static int FindParameter(IReadOnlyList<RuntimeParameterMetadata> parameters, string name)
    {
        var normalized = name.TrimStart('$', '-');
        for (var index = 0; index < parameters.Count; index++)
        {
            if (parameters[index].Name.TrimStart('$', '-').Equals(
                normalized, StringComparison.OrdinalIgnoreCase))
            {
                return index;
            }
            foreach (var alias in parameters[index].Aliases)
            {
                if (alias.Equals(normalized, StringComparison.OrdinalIgnoreCase)) return index;
            }
        }
        var candidate = -1;
        for (var index = 0; index < parameters.Count; index++)
        {
            if (parameters[index].Name.TrimStart('$', '-').StartsWith(
                normalized, StringComparison.OrdinalIgnoreCase))
            {
                if (candidate >= 0 && candidate != index) return -2;
                candidate = index;
            }
            foreach (var alias in parameters[index].Aliases)
            {
                if (!alias.StartsWith(normalized, StringComparison.OrdinalIgnoreCase)) continue;
                if (candidate >= 0 && candidate != index) return -2;
                candidate = index;
            }
        }
        return candidate;
    }

    private static int FindPositionalParameter(
        IReadOnlyList<RuntimeParameterMetadata> parameters,
        int position,
        bool[] supplied)
    {
        for (var index = 0; index < parameters.Count; index++)
        {
            if (!supplied[index] && parameters[index].Position == position) return index;
        }
        return -1;
    }

    private static IEnumerable<string> GetBindingNames(RuntimeParameterMetadata parameter)
    {
        yield return parameter.Name.TrimStart('$', '-');
        foreach (var alias in parameter.Aliases) yield return alias;
    }

    private static string Capitalize(string value) =>
        value.Length == 0 ? value : char.ToUpperInvariant(value[0]) + value[1..];
}
