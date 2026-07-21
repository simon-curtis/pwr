namespace Pwr.Language.Runtime;

internal static class CommandArgumentConverter
{
    public static bool TryBind(
        RuntimeCommand command,
        IReadOnlyList<object?> arguments,
        IReadOnlyList<string?> parameterNames,
        bool hasPipelineInput,
        object? pipelineValue,
        out object?[] convertedArguments,
        out Dictionary<string, object?> boundParameters,
        out string? selectedParameterSetName,
        out string? error)
    {
        if (command.Parameters.Count == 0)
        {
            convertedArguments = arguments.ToArray();
            boundParameters = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            selectedParameterSetName = null;
            error = null;
            return true;
        }
        if (!PipelineParameterBinder.TryBind(
            "command",
            command.Name,
            command.BindingTable,
            arguments,
            parameterNames,
            hasPipelineInput,
            pipelineValue,
            out convertedArguments,
            out var canonicalNames,
            out selectedParameterSetName,
            out error))
        {
            boundParameters = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            return false;
        }
        boundParameters = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < convertedArguments.Length; index++)
        {
            if (canonicalNames[index] is { } parameterName)
            {
                boundParameters[parameterName] = convertedArguments[index];
            }
        }
        return true;
    }
}
