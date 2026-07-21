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
        out string? selectedParameterSetName,
        out string? error)
    {
        convertedArguments = arguments.ToArray();
        boundParameters = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        selectedParameterSetName = null;
        Span<bool> supplied = command.Parameters.Count <= 128
            ? stackalloc bool[command.Parameters.Count]
            : new bool[command.Parameters.Count];
        for (var index = 0; index < convertedArguments.Length && index < parameterNames.Count; index++)
        {
            if (parameterNames[index] is not { } parameterName) continue;
            var parameterIndex = FindParameter(command.Parameters, parameterName);
            if (parameterIndex < 0) continue;
            var parameter = command.Parameters[parameterIndex];
            if (!PowerShellValueConverter.TryConvert(
                convertedArguments[index], parameter.Type, out convertedArguments[index]))
            {
                error = PowerShellValueConverter.CreateBindingError(
                    "command", command.Name, parameter.Name, arguments[index], parameter.Type);
                return false;
            }
            boundParameters[parameter.Name] = convertedArguments[index];
            supplied[parameterIndex] = true;
        }
        var resolution = ParameterSetResolver.Resolve(
            command.ParameterSetNames,
            command.ParameterSets,
            command.MandatoryParameters,
            supplied,
            command.DefaultParameterSetName,
            out selectedParameterSetName);
        if (resolution is ParameterSetResolution.Ambiguous or ParameterSetResolution.NoMatch)
        {
            error = resolution == ParameterSetResolution.NoMatch
                ? $"Arguments do not match any parameter set for command '{command.Name}'."
                : $"Parameter set cannot be resolved for command '{command.Name}' using the specified arguments.";
            return false;
        }
        for (var parameterIndex = 0; parameterIndex < command.Parameters.Count; parameterIndex++)
        {
            if (!ParameterSetResolver.IsMandatory(
                parameterIndex,
                selectedParameterSetName,
                command.ParameterSets,
                command.MandatoryParameters) || supplied[parameterIndex])
            {
                continue;
            }
            error = $"Missing mandatory parameter '{command.Parameters[parameterIndex].Name}' " +
                $"for command '{command.Name}'.";
            return false;
        }
        error = null;
        return true;
    }

    private static int FindParameter(IReadOnlyList<CommandParameter> parameters, string name)
    {
        for (var index = 0; index < parameters.Count; index++)
        {
            if (parameters[index].Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return index;
        }
        return -1;
    }
}
