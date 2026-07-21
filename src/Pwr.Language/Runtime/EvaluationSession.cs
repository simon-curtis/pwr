using Pwr.Language.Semantics;
using Pwr.Language.Runtime.Providers;

namespace Pwr.Language.Runtime;

public sealed class EvaluationSession : ISemanticResolver
{
    private const int MaximumErrorHistory = 256;

    private readonly RuntimeScope _globalScope;
    private readonly AsyncLocal<RuntimeScope?> _currentScope = new();
    private readonly AsyncLocal<RuntimeScope?> _modulePublicationScope = new();
    private long _nextScopeId;
    private RuntimeScope CurrentRuntimeScope => _currentScope.Value ?? _globalScope;
    internal Dictionary<string, VariableState> Variables => CurrentRuntimeScope.Variables;
    internal RuntimeScope ActiveScope => CurrentRuntimeScope;
    internal RuntimeScope ModulePublicationScope =>
        _modulePublicationScope.Value ?? CurrentRuntimeScope;
    internal RuntimeScope RootScope => _globalScope;
    private readonly Dictionary<string, RuntimeCommand> _commands = new(StringComparer.OrdinalIgnoreCase);
    private ModuleRuntime? _modules;
    private ProviderSession? _providers;
    private readonly object _moduleCommandGate = new();
    private bool _moduleCommandsRegistered;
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
    private ModuleRuntime Modules => _modules ??= new ModuleRuntime(this);

    /// <summary>Session-local providers, drives, and current locations.</summary>
    public ProviderSession Providers => _providers ??= new ProviderSession(this);

    internal string? NativeWorkingDirectory => _providers?.GetNativeWorkingDirectory();

    internal IReadOnlyDictionary<string, object?> VisibleVariables() =>
        CurrentRuntimeScope.EnumerateVariables().ToDictionary(
            item => item.Key.TrimStart('$'), item => item.Value.Value,
            StringComparer.OrdinalIgnoreCase);

    internal IReadOnlyDictionary<string, object?> VisibleFunctions() =>
        CurrentRuntimeScope.EnumerateFunctions().ToDictionary(
            item => item.Key, item => (object?)item.Key, StringComparer.OrdinalIgnoreCase);

    internal IReadOnlyDictionary<string, object?> VisibleAliases() =>
        CurrentRuntimeScope.EnumerateAliases().ToDictionary(
            item => item.Key, item => (object?)item.Value, StringComparer.OrdinalIgnoreCase);

    internal void SetAlias(string name, string target) => CurrentRuntimeScope.Aliases[name] = target;
    internal bool RemoveAlias(string name) => CurrentRuntimeScope.Aliases.Remove(name);
    internal bool RemoveFunction(string name) => CurrentRuntimeScope.Functions.Remove(name);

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
        _globalScope = new RuntimeScope(
            Interlocked.Increment(ref _nextScopeId), RuntimeScopeKind.Global, "global", null);
        Variables["$LASTEXITCODE"] = new VariableState(
            TypeSymbol.Int, IsExplicitlyTyped: true, 0L);
        Variables["$Error"] = new VariableState(TypeSymbol.Any, IsExplicitlyTyped: false, Array.Empty<object?>());
        Variables["$ErrorActionPreference"] = new VariableState(
            TypeSymbol.String, IsExplicitlyTyped: false, "Continue");
        Variables["$PSModuleAutoLoadingPreference"] = new VariableState(
            TypeSymbol.String, IsExplicitlyTyped: false, "All");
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

    /// <summary>Ordered roots searched for discoverable modules.</summary>
    public IReadOnlyList<string> ModulePaths
    {
        get => Modules.SearchPaths;
        set => Modules.SearchPaths = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>Returns modules currently loaded in this session.</summary>
    public IReadOnlyList<ModuleInfo> GetModules() => Modules.GetModules();

    /// <summary>Discovers, initializes, and publishes a script or manifest module.</summary>
    public ModuleInfo ImportModule(ModuleImportRequest request) => Modules.Import(request);

    /// <summary>Removes every loaded version of a named module from command resolution.</summary>
    public bool RemoveModule(string name) => Modules.Remove(name);

    private void RegisterModuleCommands()
    {
        RegisterCommand(
            "Import-Module",
            context =>
            {
                var request = new ModuleImportRequest(
                    Convert.ToString(context.BoundParameters["$Name"],
                        System.Globalization.CultureInfo.InvariantCulture)!,
                    ParseVersion(context.BoundParameters.GetValueOrDefault("$MinimumVersion")),
                    ParseVersion(context.BoundParameters.GetValueOrDefault("$MaximumVersion")),
                    ParseVersion(context.BoundParameters.GetValueOrDefault("$RequiredVersion")),
                    Convert.ToString(context.BoundParameters.GetValueOrDefault("$Prefix"),
                        System.Globalization.CultureInfo.InvariantCulture),
                    IsTrue(context.BoundParameters.GetValueOrDefault("$NoClobber")),
                    IsTrue(context.BoundParameters.GetValueOrDefault("$Force")),
                    IsTrue(context.BoundParameters.GetValueOrDefault("$Global")) ||
                    string.Equals(Convert.ToString(
                        context.BoundParameters.GetValueOrDefault("$Scope"),
                        System.Globalization.CultureInfo.InvariantCulture),
                        "Global", StringComparison.OrdinalIgnoreCase),
                    IsTrue(context.BoundParameters.GetValueOrDefault("$PassThru")));
                var scope = Convert.ToString(
                    context.BoundParameters.GetValueOrDefault("$Scope"),
                    System.Globalization.CultureInfo.InvariantCulture);
                request = request with
                {
                    Local = string.Equals(scope, "Local", StringComparison.OrdinalIgnoreCase),
                };
                var module = ImportModule(request);
                return request.PassThru ? CommandResult.FromOutput(module) : CommandResult.FromOutput();
            },
            TypeSymbol.Any,
            "Microsoft.PowerShell.Core",
            [
                new CommandParameter("Name", TypeSymbol.String, Position: 0, Mandatory: true),
                new CommandParameter("MinimumVersion", TypeSymbol.String),
                new CommandParameter("MaximumVersion", TypeSymbol.String),
                new CommandParameter("RequiredVersion", TypeSymbol.String),
                new CommandParameter("Prefix", TypeSymbol.String),
                new CommandParameter("NoClobber", TypeSymbol.Switch),
                new CommandParameter("Force", TypeSymbol.Switch),
                new CommandParameter("Global", TypeSymbol.Switch),
                new CommandParameter("Scope", TypeSymbol.String),
                new CommandParameter("PassThru", TypeSymbol.Switch),
            ]);
        RegisterCommand(
            "Get-Module",
            context =>
            {
                var name = Convert.ToString(context.BoundParameters.GetValueOrDefault("$Name"),
                    System.Globalization.CultureInfo.InvariantCulture);
                return new CommandResult(GetModules().Where(module => string.IsNullOrEmpty(name) ||
                    System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(
                        name, module.Name, ignoreCase: true)).Cast<object?>(), []);
            },
            TypeSymbol.Any,
            "Microsoft.PowerShell.Core",
            [new CommandParameter("Name", TypeSymbol.String, Position: 0)]);
        RegisterCommand(
            "Remove-Module",
            context =>
            {
                var name = Convert.ToString(context.BoundParameters["$Name"],
                    System.Globalization.CultureInfo.InvariantCulture)!;
                if (!RemoveModule(name)) ReportError($"Module '{name}' is not loaded.");
                return CommandResult.FromOutput();
            },
            parameters: [new CommandParameter("Name", TypeSymbol.String, Position: 0, Mandatory: true)]);
        RegisterCommand(
            "Export-ModuleMember",
            context =>
            {
                Modules.Export(
                    ToPatterns(context.BoundParameters.GetValueOrDefault("$Function")),
                    ToPatterns(context.BoundParameters.GetValueOrDefault("$Alias")),
                    ToPatterns(context.BoundParameters.GetValueOrDefault("$Variable")));
                return CommandResult.FromOutput();
            },
            parameters:
            [
                new CommandParameter("Function", TypeSymbol.Any, Position: 0),
                new CommandParameter("Alias", TypeSymbol.Any),
                new CommandParameter("Variable", TypeSymbol.Any),
            ]);
        RegisterCommand(
            "Set-Alias",
            context =>
            {
                Modules.SetAlias(
                    Convert.ToString(context.BoundParameters["$Name"],
                        System.Globalization.CultureInfo.InvariantCulture)!,
                    Convert.ToString(context.BoundParameters["$Value"],
                        System.Globalization.CultureInfo.InvariantCulture)!);
                return CommandResult.FromOutput();
            },
            parameters:
            [
                new CommandParameter("Name", TypeSymbol.String, Position: 0, Mandatory: true),
                new CommandParameter("Value", TypeSymbol.String, Position: 1, Mandatory: true),
            ]);
    }

    private void EnsureModuleCommands(string name)
    {
        if (_moduleCommandsRegistered || !IsModuleCommand(name)) return;
        lock (_moduleCommandGate)
        {
            if (_moduleCommandsRegistered) return;
            RegisterModuleCommands();
            _moduleCommandsRegistered = true;
        }
    }

    private static bool IsModuleCommand(string name) => name.Equals(
        "Import-Module", StringComparison.OrdinalIgnoreCase) || name.Equals(
        "Get-Module", StringComparison.OrdinalIgnoreCase) || name.Equals(
        "Remove-Module", StringComparison.OrdinalIgnoreCase) || name.Equals(
        "Export-ModuleMember", StringComparison.OrdinalIgnoreCase) || name.Equals(
        "Set-Alias", StringComparison.OrdinalIgnoreCase);

    private static Version? ParseVersion(object? value) =>
        Version.TryParse(Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture), out var version)
            ? version : null;

    private static bool IsTrue(object? value) => value is true || value is long number && number != 0;

    private static string[] ToPatterns(object? value) => value switch
    {
        null => [],
        string text => [text],
        System.Collections.IEnumerable sequence => sequence.Cast<object?>().Select(item =>
            Convert.ToString(item, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty).ToArray(),
        _ => [Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty],
    };

    /// <summary>The scope in which the current runtime frame resolves names.</summary>
    public RuntimeScopeInfo CurrentScope => CurrentRuntimeScope.ToInfo();

    /// <summary>The root scope retained for the lifetime of this session.</summary>
    public RuntimeScopeInfo GlobalScope => _globalScope.ToInfo();

    /// <summary>Resolves a variable through the active scope chain.</summary>
    public object? GetVariableValue(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return GetVariable(name.StartsWith('$') ? name : "$" + name);
    }

    /// <summary>Writes an untyped variable to the selected active, script, or global scope.</summary>
    public void SetVariableValue(string name, object? value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        SetVariable(name.StartsWith('$') ? name : "$" + name, value, TypeSymbol.Any, false);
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
            var (scope, normalizedName, localOnly) = ResolveVariableTarget(name, forWrite: false);
            if (localOnly) return scope.Variables.GetValueOrDefault(normalizedName)?.Value;
            return scope.TryGetVariable(normalizedName, out var state) ? state.Value : null;
        }
        lock (_streamGate) return _errorHistory.ToArray();
    }

    internal void SetVariable(string name, object? value, TypeSymbol type, bool isExplicitlyTyped)
    {
        var (scope, normalizedName, _) = ResolveVariableTarget(name, forWrite: true);
        var explicitlyTyped = isExplicitlyTyped ||
            scope.Variables.GetValueOrDefault(normalizedName)?.IsExplicitlyTyped == true;
        scope.Variables[normalizedName] = new VariableState(type, explicitlyTyped, value);
    }

    internal VariableState? GetVariableState(string name)
    {
        var (scope, normalizedName, localOnly) = ResolveVariableTarget(name, forWrite: false);
        if (localOnly) return scope.Variables.GetValueOrDefault(normalizedName);
        return scope.TryGetVariable(normalizedName, out var state) ? state : null;
    }

    internal VariableState? GetLocalVariableState(string name)
    {
        var (scope, normalizedName, _) = ResolveVariableTarget(name, forWrite: true);
        return scope.Variables.GetValueOrDefault(normalizedName);
    }

    internal void SetVariableState(string name, VariableState state)
    {
        var (scope, normalizedName, _) = ResolveVariableTarget(name, forWrite: true);
        scope.Variables[normalizedName] = state;
    }

    internal void RemoveVariable(string name)
    {
        var (scope, normalizedName, _) = ResolveVariableTarget(name, forWrite: true);
        scope.Variables.Remove(normalizedName);
    }

    internal void RegisterFunctions(BytecodeProgram program)
    {
        foreach (var function in program.Functions.Values)
        {
            CurrentRuntimeScope.Functions[function.Name] =
                new SessionFunction(function, program, CurrentRuntimeScope);
        }
    }

    internal bool TryGetFunction(string name, out SessionFunction function) =>
        _modules?.TryResolveFunction(name, out function!) == true ||
        CurrentRuntimeScope.TryGetFunction(name, out function!);

    internal bool HasRegisteredCommand(string name) => _commands.ContainsKey(name);

    internal void SynchronizeExportedVariables(RuntimeScope scope) =>
        _modules?.SynchronizeExportedVariables(scope);

    internal IDisposable EnterScope(RuntimeScope scope)
    {
        var previous = CurrentRuntimeScope;
        _currentScope.Value = scope;
        return new ScopeLease(this, previous);
    }

    internal bool IsActiveScope(RuntimeScope scope) => ReferenceEquals(CurrentRuntimeScope, scope);

    internal IDisposable EnterFunctionPublicationScope(string name)
    {
        var previous = _modulePublicationScope.Value;
        _modulePublicationScope.Value = CreateScope(
            RuntimeScopeKind.Local, name, previous ?? CurrentRuntimeScope);
        return new ModulePublicationLease(this, previous);
    }

    internal IDisposable EnterScriptPublicationScope(string name)
    {
        var previous = _modulePublicationScope.Value;
        _modulePublicationScope.Value = CreateScope(
            RuntimeScopeKind.Script, name, previous ?? CurrentRuntimeScope);
        return new ModulePublicationLease(this, previous);
    }

    internal void RestoreModulePublicationScope(RuntimeScope? scope) =>
        _modulePublicationScope.Value = scope;

    internal RuntimeScope CreateScope(RuntimeScopeKind kind, string name, RuntimeScope? parent = null) =>
        new(Interlocked.Increment(ref _nextScopeId), kind, name, parent ?? CurrentRuntimeScope);

    internal void RestoreScope(RuntimeScope scope) => _currentScope.Value = scope;

    private (RuntimeScope Scope, string Name, bool LocalOnly) ResolveVariableTarget(
        string name,
        bool forWrite)
    {
        var separator = name.IndexOf(':');
        if (separator <= 0) return (CurrentRuntimeScope, name, false);
        var prefix = name[..separator].TrimStart('$');
        var normalized = "$" + name[(separator + 1)..].TrimStart('$');
        if (prefix.Equals("global", StringComparison.OrdinalIgnoreCase))
            return (_globalScope, normalized, true);
        if (prefix.Equals("local", StringComparison.OrdinalIgnoreCase))
            return (CurrentRuntimeScope, normalized, true);
        if (prefix.Equals("private", StringComparison.OrdinalIgnoreCase))
            return (CurrentRuntimeScope, normalized, true);
        if (prefix.Equals("script", StringComparison.OrdinalIgnoreCase))
        {
            var scope = CurrentRuntimeScope;
            while (scope.Parent is not null && scope.Kind is not (RuntimeScopeKind.Script or RuntimeScopeKind.Module))
                scope = scope.Parent;
            return (scope, normalized, true);
        }
        return (CurrentRuntimeScope, name, forWrite);
    }

    internal bool TryInvokeCommand(
        string name,
        IReadOnlyList<object?> arguments,
        IReadOnlyList<string?> parameterNames,
        IEnumerable<object?> pipelineInput,
        bool hasPipelineInput,
        out CommandResult result)
    {
        EnsureModuleCommands(name);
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
        if (CurrentRuntimeScope.TryGetVariable(name, out var variable))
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
        EnsureModuleCommands(name);
        if (TryGetFunction(name, out var registered))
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
        if (Modules.TryAutoload(name, out _))
            return TryResolveCommand(name, arguments, out definition);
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

internal sealed record SessionFunction(
    BytecodeFunction Function,
    BytecodeProgram Program,
    RuntimeScope Owner);
