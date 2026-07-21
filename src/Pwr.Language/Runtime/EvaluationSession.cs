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
    private readonly List<string> _warningOutput = [];
    private readonly List<string> _verboseOutput = [];
    private readonly List<string> _debugOutput = [];
    private readonly List<string> _informationOutput = [];
    private readonly List<string> _progressOutput = [];
    private readonly object _streamGate = new();
    private PipelineExecutionMetrics? _lastPipelineMetrics;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<int, PipelineExecutionPlan>
        _activePipelines = new();
    private int _nextPipelineId;
    private int _pipelineCapacity = PipelineExecutionPlan.DefaultCapacity;

    /// <summary>Cancellation observed by bytecode loops and command invocations.</summary>
    public CancellationToken CancellationToken { get; set; }

    /// <summary>Maximum records buffered between asynchronous pipeline stages.</summary>
    public int PipelineCapacity
    {
        get => _pipelineCapacity;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            _pipelineCapacity = value;
        }
    }

    /// <summary>Completion metrics for the most recently drained asynchronous or native pipeline.</summary>
    public PipelineExecutionMetrics? LastPipelineMetrics => Volatile.Read(ref _lastPipelineMetrics);

    /// <summary>Number of asynchronous pipeline plans that have not completed disposal.</summary>
    public int ActivePipelineCount => _activePipelines.Count;

    /// <summary>Requests cancellation of every active asynchronous or native pipeline.</summary>
    public void CancelActivePipelines()
    {
        foreach (var plan in _activePipelines.Values) plan.Cancel();
    }

    /// <summary>Waits for all currently active pipeline stages to stop.</summary>
    public async ValueTask WaitForPipelinesAsync(CancellationToken cancellationToken = default)
    {
        while (!_activePipelines.IsEmpty)
        {
            var plans = _activePipelines.Values.ToArray();
            if (plans.Length == 0) return;
            try
            {
                await Task.WhenAll(plans.Select(plan => plan.Completion))
                    .WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                foreach (var plan in plans) plan.Complete();
            }
        }
    }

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
        ArgumentNullException.ThrowIfNull(handler);
        RegisterCommandCore(name, handler, null, outputType, module, parameters, defaultParameterSetName);
    }

    /// <summary>Registers or replaces a bounded asynchronous command for subsequent compilations.</summary>
    public void RegisterAsyncCommand(
        string name,
        AsyncCommandHandler handler,
        TypeSymbol? outputType = null,
        string module = "session",
        IReadOnlyList<CommandParameter>? parameters = null,
        string? defaultParameterSetName = null)
    {
        ArgumentNullException.ThrowIfNull(handler);
        RegisterCommandCore(name, null, handler, outputType, module, parameters, defaultParameterSetName);
    }

    private void RegisterCommandCore(
        string name,
        CommandHandler? handler,
        AsyncCommandHandler? asyncHandler,
        TypeSymbol? outputType,
        string module,
        IReadOnlyList<CommandParameter>? parameters,
        string? defaultParameterSetName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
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
            name, outputType ?? TypeSymbol.Any, handler, asyncHandler,
            module, normalizedParameters, normalizedDefaultSetName);
    }

    internal object? GetVariable(string name)
    {
        if (!name.Equals("$Error", StringComparison.OrdinalIgnoreCase))
        {
            return Variables.GetValueOrDefault(name)?.Value;
        }
        lock (_streamGate) return _errorHistory.ToArray();
    }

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
            if (command.IsAsync)
            {
                result = InvokeAsyncCommand(command, arguments, parameterNames, pipelineInput, hasPipelineInput);
                return true;
            }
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
            result = command.Handler!(new CommandContext(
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

    private CommandResult InvokeAsyncCommand(
        RuntimeCommand command,
        IReadOnlyList<object?> arguments,
        IReadOnlyList<string?> parameterNames,
        IEnumerable<object?> pipelineInput,
        bool hasPipelineInput)
    {
        var (plan, input) = GetOrCreatePipelinePlan(pipelineInput);
        PipelinePort output;
        if (hasPipelineInput && command.AcceptsPipelineInput)
        {
            output = plan.AddStage(command.Name, input,
                (record, cancellationToken) => InvokeAsyncPipelineRecord(
                    command, arguments, parameterNames, record, cancellationToken));
        }
        else
        {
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
            var action = GetErrorAction(boundParameters);
            output = plan.AddSingleInvocationStage(
                command.Name,
                input,
                (values, cancellationToken) => command.AsyncHandler!(new AsyncCommandContext(
                    convertedArguments,
                    boundParameters,
                    values,
                    hasPipelineInput,
                    cancellationToken,
                    selectedParameterSetName)),
                result =>
                {
                    CompleteCommandErrors(result.Errors, action, allowThrow: true);
                    CompleteCommandStreams(result.Streams);
                });
        }

        return new CommandResult(plan.CreateEnumerable(output), []);
    }

    private async IAsyncEnumerable<PipelineRecordEnvelope> InvokeAsyncPipelineRecord(
        RuntimeCommand command,
        IReadOnlyList<object?> arguments,
        IReadOnlyList<string?> parameterNames,
        PipelineRecordEnvelope record,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (!CommandArgumentConverter.TryBind(
            command,
            arguments,
            parameterNames,
            hasPipelineInput: true,
            record.Value,
            out var convertedArguments,
            out var boundParameters,
            out var selectedParameterSetName,
            out var bindingError))
        {
            CompleteCommandErrors(
                [bindingError!], GetPipelineErrorAction(command, arguments, parameterNames), allowThrow: true);
            yield break;
        }

        var result = await command.AsyncHandler!(new AsyncCommandContext(
            convertedArguments,
            boundParameters,
            AsyncEnumerableAdapter.Single(record.Value, cancellationToken),
            HasPipelineInput: true,
            cancellationToken,
            selectedParameterSetName)).ConfigureAwait(false);
        await foreach (var value in result.Output.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            yield return new PipelineRecordEnvelope(record.Sequence, value);
        }
        CompleteCommandErrors(result.Errors, GetErrorAction(boundParameters), allowThrow: true);
        CompleteCommandStreams(result.Streams);
    }

    internal (PipelineExecutionPlan Plan, PipelinePort Input) GetOrCreatePipelinePlan(
        IEnumerable<object?> pipelineInput)
    {
        if (pipelineInput is PipelineEnumerable existing)
        {
            return (existing.Plan, existing.Port);
        }
        var pipelineId = Interlocked.Increment(ref _nextPipelineId);
        PipelineExecutionPlan? plan = null;
        plan = new PipelineExecutionPlan(
            PipelineCapacity,
            metrics =>
            {
                Volatile.Write(ref _lastPipelineMetrics, metrics);
                _activePipelines.TryRemove(pipelineId, out _);
            },
            CancellationToken);
        _activePipelines[pipelineId] = plan;
        return (plan, plan.AddSource(pipelineInput));
    }

    private RuntimeErrorAction GetPipelineErrorAction(
        RuntimeCommand command,
        IReadOnlyList<object?> arguments,
        IReadOnlyList<string?> parameterNames)
    {
        for (var index = 0; index < parameterNames.Count && index < arguments.Count; index++)
        {
            var suppliedName = parameterNames[index]?.TrimStart('-', '$');
            if (suppliedName is null) continue;
            var parameter = command.Parameters.FirstOrDefault(candidate =>
                candidate.Name.TrimStart('$').Equals(suppliedName, StringComparison.OrdinalIgnoreCase) ||
                candidate.Aliases!.Contains(suppliedName, StringComparer.OrdinalIgnoreCase));
            if (parameter?.Name.Equals("$ErrorAction", StringComparison.OrdinalIgnoreCase) != true) continue;
            if (Enum.TryParse<RuntimeErrorAction>(
                Convert.ToString(arguments[index], System.Globalization.CultureInfo.InvariantCulture),
                ignoreCase: true,
                out var action))
            {
                return action;
            }
        }
        return GetErrorAction(new Dictionary<string, object?>());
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
            var recordResult = command.Handler!(new CommandContext(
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
                if (!completed) CompleteOnce(errors, allowThrow: false);
            }
            CompleteOnce(errors, allowThrow: true);
        }

        void CompleteOnce(IReadOnlyList<string> errors, bool allowThrow)
        {
            if (Interlocked.Exchange(ref reported, 1) != 0) return;
            CompleteCommandErrors(errors, action, allowThrow);
            CompleteCommandStreams(result.Streams);
        }
    }

    internal void CompleteCommandErrors(
        IReadOnlyList<string> errors,
        RuntimeErrorAction action,
        bool allowThrow)
    {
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

    internal int ErrorCount
    {
        get { lock (_streamGate) return _errorOutput.Count; }
    }

    internal PipelineStreamIndices GetStreamIndices()
    {
        lock (_streamGate)
        {
            return new PipelineStreamIndices(
                _errorOutput.Count,
                _warningOutput.Count,
                _verboseOutput.Count,
                _debugOutput.Count,
                _informationOutput.Count,
                _progressOutput.Count);
        }
    }

    internal IReadOnlyList<string> GetErrorsSince(int index)
    {
        lock (_streamGate) return index >= _errorOutput.Count ? [] : _errorOutput[index..].ToArray();
    }

    internal IReadOnlyList<RuntimeErrorRecord> GetErrorRecordsSince(int index)
    {
        lock (_streamGate)
        {
            return index >= _errorOutputRecords.Count ? [] : _errorOutputRecords[index..].ToArray();
        }
    }

    internal IReadOnlyList<RuntimeErrorRecord> GetErrorHistory()
    {
        lock (_streamGate) return _errorHistory.ToArray();
    }

    internal PipelineStreamOutput GetStreamsSince(PipelineStreamIndices indices)
    {
        lock (_streamGate)
        {
            return new PipelineStreamOutput(
                GetSince(_warningOutput, indices.Warning),
                GetSince(_verboseOutput, indices.Verbose),
                GetSince(_debugOutput, indices.Debug),
                GetSince(_informationOutput, indices.Information),
                GetSince(_progressOutput, indices.Progress));
        }
    }

    internal void CompleteCommandStreams(
        CommandStreamOutput? streams)
    {
        if (streams is null) return;
        lock (_streamGate)
        {
            if (streams.Warnings is not null) _warningOutput.AddRange(streams.Warnings);
            if (streams.Verbose is not null) _verboseOutput.AddRange(streams.Verbose);
            if (streams.Debug is not null) _debugOutput.AddRange(streams.Debug);
            if (streams.Information is not null) _informationOutput.AddRange(streams.Information);
            if (streams.Progress is not null) _progressOutput.AddRange(streams.Progress);
        }
    }

    private static string[] GetSince(List<string> values, int index) =>
        index >= values.Count ? [] : values[index..].ToArray();

    internal void ReportError(string error) => RecordError(RuntimeErrorRecord.FromMessage(error), writeOutput: true);

    internal void RecordError(ScriptThrowException exception, bool writeOutput)
    {
        lock (_streamGate)
        {
            if (!exception.IsRecorded)
            {
                AddToErrorHistory(exception.ErrorRecord);
                exception.MarkRecorded();
            }
            if (writeOutput) WriteError(exception.ErrorRecord);
        }
    }

    internal void RecordError(RuntimeErrorRecord error, bool writeOutput)
    {
        lock (_streamGate)
        {
            AddToErrorHistory(error);
            if (writeOutput) WriteError(error);
        }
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

internal readonly record struct PipelineStreamIndices(
    int Error,
    int Warning,
    int Verbose,
    int Debug,
    int Information,
    int Progress);

internal sealed record PipelineStreamOutput(
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> Verbose,
    IReadOnlyList<string> Debug,
    IReadOnlyList<string> Information,
    IReadOnlyList<string> Progress);

internal enum RuntimeErrorAction : byte
{
    Continue,
    SilentlyContinue,
    Ignore,
    Stop,
}

internal sealed record SessionFunction(BytecodeFunction Function, BytecodeProgram Program);
