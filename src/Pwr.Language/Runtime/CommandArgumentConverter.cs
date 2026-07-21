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
            if (!PowerShellValueConverter.TryConvert(
                convertedArguments[index], parameter.Type, out convertedArguments[index]))
            {
                error = PowerShellValueConverter.CreateBindingError(
                    "command", command.Name, parameter.Name, arguments[index], parameter.Type);
                return false;
            }
            boundParameters[parameter.Name] = convertedArguments[index];
        }
        CommandParameter? missing = null;
        foreach (var parameter in command.Parameters)
        {
            if (!parameter.Mandatory || boundParameters.ContainsKey(parameter.Name)) continue;
            missing = parameter;
            break;
        }
        if (missing is not null)
        {
            error = $"Missing mandatory parameter '{missing.Name}' for command '{command.Name}'.";
            return false;
        }
        error = null;
        return true;
    }

}
