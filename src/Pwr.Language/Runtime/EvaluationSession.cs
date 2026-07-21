using Pwr.Language.Semantics;

namespace Pwr.Language.Runtime;

public sealed class EvaluationSession : ISemanticResolver
{
    private const int MaximumErrorHistory = 256;

    internal Dictionary<string, VariableState> Variables { get; } = new(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<string, SessionFunction> _functions = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, RuntimeCommand> _commands = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string?> _nativeCommands = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _errorOutput = [];
    private readonly List<RuntimeErrorRecord> _errorOutputRecords = [];
    private readonly List<RuntimeErrorRecord> _errorHistory = [];

    /// <summary>Cancellation observed by bytecode loops and command invocations.</summary>
    public CancellationToken CancellationToken { get; set; }

    public EvaluationSession()
    {
        Variables["$LASTEXITCODE"] = new VariableState(
            TypeSymbol.Int, IsExplicitlyTyped: true, 0L);
        Variables["$Error"] = new VariableState(TypeSymbol.Any, IsExplicitlyTyped: false, Array.Empty<object?>());
        Variables["$ErrorActionPreference"] = new VariableState(
            TypeSymbol.String, IsExplicitlyTyped: false, "Continue");
        RegisterCommand("Write-Output", context => new CommandResult(
            context.PipelineInput.Concat(context.Arguments), []));
        RegisterCommand("Out-String", context => CommandResult.FromOutput(string.Join(
            Environment.NewLine,
            (context.HasPipelineInput ? context.PipelineInput : context.Arguments)
                .Select(value => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)))));
        RegisterCommand(
            "Write-Error",
            context => new CommandResult(
                [],
                [Convert.ToString(
                    context.BoundParameters["$Message"],
                    System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty]),
            parameters:
            [
                new CommandParameter("Message", TypeSymbol.String, Position: 0, Mandatory: true),
                new CommandParameter("ErrorAction", TypeSymbol.String, Aliases: ["ea"]),
            ]);
    }

    /// <summary>Registers or replaces a command available to subsequent compilations.</summary>
    public void RegisterCommand(
        string name,
        CommandHandler handler,
        TypeSymbol? outputType = null,
        string module = "session",
        IReadOnlyList<CommandParameter>? parameters = null,
        string? defaultParameterSetName = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(handler);
        var normalizedParameters = (parameters ?? []).Select(parameter =>
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(parameter.Name);
            if (parameter.Position < -1)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(parameters), parameter.Position, "A command parameter position must be -1 or greater.");
            }
            var parameterName = parameter.Name.StartsWith('$') ? parameter.Name : $"${parameter.Name}";
            if (parameterName.Length == 1)
            {
                throw new ArgumentException("A command parameter name cannot be empty.", nameof(parameters));
            }
            var aliases = (parameter.Aliases ?? []).Select(alias =>
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(alias);
                var normalized = alias.TrimStart('$', '-');
                if (normalized.Length == 0)
                {
                    throw new ArgumentException("A command parameter alias cannot be empty.", nameof(parameters));
                }
                return normalized;
            }).ToArray();
            var parameterSets = (parameter.ParameterSets ?? []).Select(parameterSet =>
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(parameterSet.Name);
                var setName = parameterSet.Name.Trim();
                if (setName.Equals("__AllParameterSets", StringComparison.OrdinalIgnoreCase))
                {
                    throw new ArgumentException(
                        "Use an empty parameter-set list for a parameter shared by all sets.", nameof(parameters));
                }
                return parameterSet with { Name = setName };
            }).ToArray();
            if (parameterSets.Select(parameterSet => parameterSet.Name)
                .Distinct(StringComparer.OrdinalIgnoreCase).Count() != parameterSets.Length)
            {
                throw new ArgumentException(
                    $"Parameter '{parameterName}' declares the same parameter set more than once.",
                    nameof(parameters));
            }
            ParameterValidator.ValidateDefinitions(
                parameter.Validations ?? [], parameterName, nameof(parameters));
            return parameter with
            {
                Name = parameterName,
                Aliases = aliases,
                ParameterSets = parameterSets,
                Validations = parameter.Validations ?? [],
            };
        }).ToArray();
        if (normalizedParameters.Select(parameter => parameter.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase).Count() != normalizedParameters.Length)
        {
            throw new ArgumentException("Command parameter names must be unique.", nameof(parameters));
        }
        if (normalizedParameters.Where(parameter => parameter.Position >= 0)
            .Select(parameter => parameter.Position).Distinct().Count() !=
            normalizedParameters.Count(parameter => parameter.Position >= 0))
        {
            throw new ArgumentException("Positional command parameter positions must be unique.", nameof(parameters));
        }
        var parameterIdentifiers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var parameter in normalizedParameters)
        {
            if (!parameterIdentifiers.Add(parameter.Name.TrimStart('$')) ||
                parameter.Aliases!.Any(alias => !parameterIdentifiers.Add(alias)))
            {
                throw new ArgumentException(
                    "Command parameter names and aliases must be unique.", nameof(parameters));
            }
        }
        var normalizedDefaultSetName = defaultParameterSetName?.Trim();
        if (normalizedDefaultSetName is { Length: 0 })
        {
            throw new ArgumentException("A default parameter-set name cannot be empty.", nameof(defaultParameterSetName));
        }
        _commands[name] = new RuntimeCommand(
            name, outputType ?? TypeSymbol.Any, handler, module, normalizedParameters, normalizedDefaultSetName);
    }

    internal object? GetVariable(string name) => name.Equals("$Error", StringComparison.OrdinalIgnoreCase)
        ? _errorHistory.ToArray()
        : Variables.GetValueOrDefault(name)?.Value;

    internal void SetVariable(string name, object? value, TypeSymbol type, bool isExplicitlyTyped)
    {
        var explicitlyTyped = isExplicitlyTyped ||
            Variables.GetValueOrDefault(name)?.IsExplicitlyTyped == true;
        Variables[name] = new VariableState(type, explicitlyTyped, value);
    }

    internal void RegisterFunctions(BytecodeProgram program)
    {
        foreach (var function in program.Functions.Values)
        {
            _functions[function.Name] = new SessionFunction(function, program);
        }
    }

    internal bool TryGetFunction(string name, out SessionFunction function) =>
        _functions.TryGetValue(name, out function!);

    internal bool TryInvokeCommand(
        string name,
        IReadOnlyList<object?> arguments,
        IReadOnlyList<string?> parameterNames,
        IEnumerable<object?> pipelineInput,
        bool hasPipelineInput,
        out CommandResult result)
    {
        if (_commands.TryGetValue(name, out var command))
        {
            CancellationToken.ThrowIfCancellationRequested();
            if (hasPipelineInput && command.AcceptsPipelineInput)
            {
                var errors = new List<string>();
                result = TrackCommandCompletion(new CommandResult(
                    InvokePipelineRecords(command, arguments, parameterNames, pipelineInput, errors),
                    errors));
                return true;
            }
            if (!CommandArgumentConverter.TryBind(
                command,
                arguments,
                parameterNames,
                hasPipelineInput: false,
                pipelineValue: null,
                out var convertedArguments,
                out var boundParameters,
                out var selectedParameterSetName,
                out var bindingError))
            {
                throw RuntimeErrorFactory.Binding(bindingError!);
            }
            result = command.Handler(new CommandContext(
                convertedArguments,
                boundParameters,
                pipelineInput,
                hasPipelineInput,
                CancellationToken,
                selectedParameterSetName));
            result = TrackCommandCompletion(result, GetErrorAction(boundParameters));
            return true;
        }
        if (TryResolveNativeCommand(name, out var executable))
        {
            CancellationToken.ThrowIfCancellationRequested();
            result = NativeCommand.Invoke(executable, new CommandContext(
                arguments,
                new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase),
                pipelineInput,
                hasPipelineInput,
                CancellationToken), this);
            result = TrackCommandCompletion(result);
            return true;
        }
        result = null!;
        return false;
    }

    private IEnumerable<object?> InvokePipelineRecords(
        RuntimeCommand command,
        IReadOnlyList<object?> arguments,
        IReadOnlyList<string?> parameterNames,
        IEnumerable<object?> pipelineInput,
        List<string> errors)
    {
        foreach (var pipelineValue in pipelineInput)
        {
            CancellationToken.ThrowIfCancellationRequested();
            if (!CommandArgumentConverter.TryBind(
                command,
                arguments,
                parameterNames,
                hasPipelineInput: true,
                pipelineValue,
                out var convertedArguments,
                out var boundParameters,
                out var selectedParameterSetName,
                out var bindingError))
            {
                errors.Add(bindingError!);
                continue;
            }
            var recordResult = command.Handler(new CommandContext(
                convertedArguments,
                boundParameters,
                [pipelineValue],
                HasPipelineInput: true,
                CancellationToken,
                selectedParameterSetName));
            errors.AddRange(recordResult.Errors);
            foreach (var output in recordResult.Output)
            {
                CancellationToken.ThrowIfCancellationRequested();
                yield return output;
            }
        }
    }

    private CommandResult TrackCommandCompletion(
        CommandResult result,
        RuntimeErrorAction action = RuntimeErrorAction.Continue)
    {
        var reported = 0;
        return result with { Output = TrackOutput(result.Output, result.Errors) };

        IEnumerable<object?> TrackOutput(
            IEnumerable<object?> output,
            IReadOnlyList<string> errors)
        {
            var completed = false;
            try
            {
                foreach (var value in output) yield return value;
                completed = true;
            }
            finally
            {
                if (!completed) CompleteErrors(errors, allowThrow: false);
            }
            CompleteErrors(errors, allowThrow: true);
        }

        void CompleteErrors(IReadOnlyList<string> errors, bool allowThrow)
        {
            if (Interlocked.Exchange(ref reported, 1) != 0) return;
            if (action == RuntimeErrorAction.Stop && errors.Count != 0)
            {
                var record = RuntimeErrorRecord.FromException(
                    new PowerShellRuntimeException(errors[0]),
                    "WriteErrorException");
                if (allowThrow)
                {
                    throw ScriptThrowException.FromError(record, ErrorTerminationKind.Script);
                }
                RecordError(record, writeOutput: false);
                return;
            }
            if (action != RuntimeErrorAction.Ignore)
            {
                foreach (var error in errors)
                {
                    RecordError(RuntimeErrorRecord.FromMessage(error),
                        writeOutput: action == RuntimeErrorAction.Continue);
                }
            }
        }
    }

    private RuntimeErrorAction GetErrorAction(IReadOnlyDictionary<string, object?> boundParameters)
    {
        var value = boundParameters.GetValueOrDefault("$ErrorAction") ??
            GetVariable("$ErrorActionPreference") ?? "Continue";
        return Enum.TryParse<RuntimeErrorAction>(
            Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture),
            ignoreCase: true,
            out var action)
            ? action
            : RuntimeErrorAction.Continue;
    }

    internal void SetLastExitCode(int exitCode) => Variables["$LASTEXITCODE"] = new(
        TypeSymbol.Int, IsExplicitlyTyped: true, (long)exitCode);

    internal int ErrorCount => _errorOutput.Count;

    internal IReadOnlyList<string> GetErrorsSince(int index) =>
        index >= _errorOutput.Count ? [] : _errorOutput[index..].ToArray();

    internal IReadOnlyList<RuntimeErrorRecord> GetErrorRecordsSince(int index) =>
        index >= _errorOutputRecords.Count ? [] : _errorOutputRecords[index..].ToArray();

    internal IReadOnlyList<RuntimeErrorRecord> GetErrorHistory() => _errorHistory.ToArray();

    internal void ReportError(string error) => RecordError(RuntimeErrorRecord.FromMessage(error), writeOutput: true);

    internal void RecordError(ScriptThrowException exception, bool writeOutput)
    {
        if (!exception.IsRecorded)
        {
            AddToErrorHistory(exception.ErrorRecord);
            exception.MarkRecorded();
        }
        if (writeOutput) WriteError(exception.ErrorRecord);
    }

    internal void RecordError(RuntimeErrorRecord error, bool writeOutput)
    {
        AddToErrorHistory(error);
        if (writeOutput) WriteError(error);
    }

    private void AddToErrorHistory(RuntimeErrorRecord error)
    {
        _errorHistory.Insert(0, error);
        if (_errorHistory.Count > MaximumErrorHistory)
        {
            _errorHistory.RemoveRange(MaximumErrorHistory, _errorHistory.Count - MaximumErrorHistory);
        }
    }

    private void WriteError(RuntimeErrorRecord error)
    {
        _errorOutput.Add(error.Message);
        _errorOutputRecords.Add(error);
    }

    public bool TryResolveType(string name, out TypeSymbol type)
    {
        type = TypeSymbol.Lookup(name)!;
        return type is not null;
    }

    public bool TryResolveVariable(string name, out SemanticSymbolDefinition definition)
    {
        if (Variables.TryGetValue(name, out var variable))
        {
            definition = new SemanticSymbolDefinition(name, SemanticSymbolKind.Variable, variable.Type);
            return true;
        }
        definition = null!;
        return false;
    }

    public bool TryResolveCommand(
        string name,
        IReadOnlyList<string> arguments,
        out SemanticSymbolDefinition definition)
    {
        _ = arguments;
        if (_functions.TryGetValue(name, out var registered))
        {
            var function = registered.Function;
            var parameters = function.ParameterNames.Select((parameterName, index) => new SemanticSymbol(
                parameterName,
                SemanticSymbolKind.Parameter,
                function.ParameterTypes[index],
                aliases: function.ParameterAliases[index],
                isMandatory: function.MandatoryParameters[index],
                parameterSets: function.ParameterSets[index],
                valueFromPipeline: function.ValueFromPipelineParameters[index],
                valueFromPipelineByPropertyName:
                    function.ValueFromPipelineByPropertyNameParameters[index])).ToArray();
            definition = new SemanticSymbolDefinition(
                name,
                SemanticSymbolKind.Function,
                function.ReturnType,
                Module: "session",
                Parameters: parameters,
                DefaultParameterSetName: function.DefaultParameterSetName);
            return true;
        }
        if (_commands.TryGetValue(name, out var command))
        {
            var parameters = command.Parameters.Select((parameter, index) => new SemanticSymbol(
                parameter.Name,
                SemanticSymbolKind.Parameter,
                parameter.Type,
                position: parameter.Position >= 0 ? parameter.Position : null,
                aliases: parameter.Aliases,
                isMandatory: parameter.Mandatory,
                parameterSets: command.ParameterSets[index],
                valueFromPipeline: parameter.ValueFromPipeline,
                valueFromPipelineByPropertyName: parameter.ValueFromPipelineByPropertyName)).ToArray();
            definition = new SemanticSymbolDefinition(
                command.Name,
                SemanticSymbolKind.Command,
                command.OutputType,
                Module: command.Module,
                Parameters: parameters,
                DefaultParameterSetName: command.DefaultParameterSetName);
            return true;
        }
        if (TryResolveNativeCommand(name, out _))
        {
            definition = new SemanticSymbolDefinition(
                name,
                SemanticSymbolKind.Command,
                TypeSymbol.StringArray,
                Module: "native");
            return true;
        }
        definition = null!;
        return false;
    }

    public bool TryResolveMember(
        TypeSymbol receiverType,
        string memberName,
        out SemanticSymbolDefinition definition)
    {
        _ = receiverType;
        _ = memberName;
        definition = null!;
        return false;
    }

    private bool TryResolveNativeCommand(string name, out string executable)
    {
        if (_nativeCommands.TryGetValue(name, out var cached))
        {
            executable = cached!;
            return cached is not null;
        }

        executable = FindNativeCommand(name)!;
        _nativeCommands[name] = executable;
        return executable is not null;
    }

    private static string? FindNativeCommand(string name)
    {
        if ((name.Contains(Path.DirectorySeparatorChar) || name.Contains(Path.AltDirectorySeparatorChar)) &&
            File.Exists(name) && IsDirectlyExecutable(name))
        {
            return Path.GetFullPath(name);
        }

        var extensions = OperatingSystem.IsWindows()
            ? (Environment.GetEnvironmentVariable("PATHEXT") ?? ".COM;.EXE;.BAT;.CMD")
                .Split(';', StringSplitOptions.RemoveEmptyEntries)
                .Where(extension => extension.Equals(".COM", StringComparison.OrdinalIgnoreCase) ||
                    extension.Equals(".EXE", StringComparison.OrdinalIgnoreCase))
                .ToArray()
            : [string.Empty];
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var extension in extensions)
            {
                var candidate = Path.Combine(directory, OperatingSystem.IsWindows() &&
                    !Path.HasExtension(name) ? name + extension : name);
                if (File.Exists(candidate)) return candidate;
            }
        }
        return null;
    }

    private static bool IsDirectlyExecutable(string path)
    {
        if (!OperatingSystem.IsWindows()) return true;
        var extension = Path.GetExtension(path);
        return extension.Equals(".com", StringComparison.OrdinalIgnoreCase) ||
            extension.Equals(".exe", StringComparison.OrdinalIgnoreCase);
    }
}

internal sealed record VariableState(TypeSymbol Type, bool IsExplicitlyTyped, object? Value);

internal enum RuntimeErrorAction : byte
{
    Continue,
    SilentlyContinue,
    Ignore,
    Stop,
}

internal sealed record SessionFunction(BytecodeFunction Function, BytecodeProgram Program);
