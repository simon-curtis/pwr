using System.Diagnostics;
using System.Globalization;
using Pwr.Language.Semantics;

namespace Pwr.Language.Runtime;

/// <summary>Inputs supplied to a session command.</summary>
/// <param name="Arguments">Values in source order, excluding parameter-name tokens.</param>
/// <param name="BoundParameters">Values keyed by canonical parameter name, using case-insensitive lookup.</param>
/// <param name="PipelineInput">The lazily enumerated success output from the preceding pipeline stage.</param>
/// <param name="HasPipelineInput">Whether the command was invoked as a downstream pipeline stage.</param>
/// <param name="CancellationToken">The evaluation session's cancellation token.</param>
/// <param name="ParameterSetName">The selected parameter-set name, or null when no sets are declared.</param>
public sealed record CommandContext(
    IReadOnlyList<object?> Arguments,
    IReadOnlyDictionary<string, object?> BoundParameters,
    IEnumerable<object?> PipelineInput,
    bool HasPipelineInput,
    CancellationToken CancellationToken,
    string? ParameterSetName = null);

/// <summary>Success output, error output, and process status produced by a command.</summary>
public sealed record CommandResult(
    IEnumerable<object?> Output,
    IReadOnlyList<string> Errors,
    int ExitCode = 0,
    CommandStreamOutput? Streams = null)
{
    public static CommandResult FromOutput(params object?[] output) => new(output, []);
}

/// <summary>Non-success command streams, retained independently from success records.</summary>
public sealed record CommandStreamOutput(
    IReadOnlyList<string>? Warnings = null,
    IReadOnlyList<string>? Verbose = null,
    IReadOnlyList<string>? Debug = null,
    IReadOnlyList<string>? Information = null,
    IReadOnlyList<string>? Progress = null);

/// <summary>Implements a command registered in an evaluation session.</summary>
public delegate CommandResult CommandHandler(CommandContext context);

/// <summary>Describes a registered-command parameter's membership in one parameter set.</summary>
/// <param name="Name">The case-insensitive parameter-set name.</param>
/// <param name="Mandatory">Whether the parameter is mandatory when this set is selected.</param>
/// <param name="ValueFromPipeline">Whether the whole pipeline record binds in this set.</param>
/// <param name="ValueFromPipelineByPropertyName">Whether a matching record property binds in this set.</param>
public sealed record CommandParameterSet(
    string Name,
    bool Mandatory = false,
    bool ValueFromPipeline = false,
    bool ValueFromPipelineByPropertyName = false);

/// <summary>Represents a registered-command default, including an explicit null default.</summary>
/// <param name="Value">The value converted to the parameter type when the caller omits the parameter.</param>
public sealed record CommandParameterDefault(object? Value);

/// <summary>Describes a parameter accepted by a registered command.</summary>
/// <param name="Name">The parameter name, with or without a leading dollar sign.</param>
/// <param name="Type">The semantic and runtime conversion type. Switch parameters bind presence to true.</param>
/// <param name="Position">A non-negative positional index, or -1 for a named-only parameter.</param>
/// <param name="Mandatory">Whether callers must supply the parameter.</param>
/// <param name="Aliases">Optional case-insensitive alternative names, without a leading dash.</param>
/// <param name="ParameterSets">Optional set-specific membership and mandatory metadata. An empty list means all sets.</param>
/// <param name="ValueFromPipeline">Whether the whole pipeline record binds in every set.</param>
/// <param name="ValueFromPipelineByPropertyName">Whether a matching record property binds in every set.</param>
/// <param name="DefaultValue">An optional value used only when the caller omits the parameter.</param>
/// <param name="Validations">Validations applied after conversion to caller- and pipeline-supplied values.</param>
public sealed record CommandParameter(
    string Name,
    TypeSymbol Type,
    int Position = -1,
    bool Mandatory = false,
    IReadOnlyList<string>? Aliases = null,
    IReadOnlyList<CommandParameterSet>? ParameterSets = null,
    bool ValueFromPipeline = false,
    bool ValueFromPipelineByPropertyName = false,
    CommandParameterDefault? DefaultValue = null,
    IReadOnlyList<ParameterValidationMetadata>? Validations = null);

internal sealed record RuntimeCommand(
    string Name,
    TypeSymbol OutputType,
    CommandHandler? Handler,
    AsyncCommandHandler? AsyncHandler,
    string Module,
    IReadOnlyList<CommandParameter> Parameters,
    string? DefaultParameterSetName)
{
    public IReadOnlyList<IReadOnlyList<ParameterSetMetadata>> ParameterSets { get; } = Parameters.Select(parameter =>
        (IReadOnlyList<ParameterSetMetadata>)parameter.ParameterSets!.Select(parameterSet =>
            new ParameterSetMetadata(
                parameterSet.Name,
                parameterSet.Mandatory,
                parameterSet.ValueFromPipeline,
                parameterSet.ValueFromPipelineByPropertyName)).ToArray()).ToArray();

    public IReadOnlyList<bool> MandatoryParameters { get; } =
        Parameters.Select(parameter => parameter.Mandatory).ToArray();

    public IReadOnlyList<RuntimeParameterMetadata> RuntimeParameters { get; } = Parameters.Select(parameter =>
        new RuntimeParameterMetadata(
            parameter.Name,
            parameter.Type,
            parameter.Position,
            parameter.Mandatory,
            parameter.Aliases!,
            parameter.ParameterSets!.Select(parameterSet => new ParameterSetMetadata(
                parameterSet.Name,
                parameterSet.Mandatory,
                parameterSet.ValueFromPipeline,
                parameterSet.ValueFromPipelineByPropertyName)).ToArray(),
            parameter.ValueFromPipeline,
            parameter.ValueFromPipelineByPropertyName,
            parameter.Validations ?? [],
            parameter.DefaultValue)).ToArray();

    private RuntimeParameterBindingTable? _bindingTable;

    public RuntimeParameterBindingTable BindingTable =>
        _bindingTable ??= new RuntimeParameterBindingTable(RuntimeParameters, DefaultParameterSetName);

    public bool AcceptsPipelineInput => BindingTable.AcceptsPipelineInput;

    public bool IsAsync => AsyncHandler is not null;

    public IReadOnlyList<string> ParameterSetNames { get; } = ParameterSetResolver.GetSetNames(
        Parameters.Select(parameter =>
            (IReadOnlyList<ParameterSetMetadata>)parameter.ParameterSets!.Select(parameterSet =>
                new ParameterSetMetadata(
                    parameterSet.Name,
                    parameterSet.Mandatory,
                    parameterSet.ValueFromPipeline,
                    parameterSet.ValueFromPipelineByPropertyName)).ToArray()).ToArray(),
        DefaultParameterSetName);
}

internal sealed record PipelineStream(IEnumerable<object?> Values);

internal static class NativeCommand
{
    public static CommandResult Invoke(
        string executable,
        CommandContext context,
        EvaluationSession session)
    {
        var (plan, input) = session.GetOrCreatePipelinePlan(context.PipelineInput);
        var output = plan.AddStreamingStage(
            $"native:{Path.GetFileName(executable)}",
            input,
            (values, emit, cancellationToken) => StreamAsync(
                executable, context.Arguments, values, context.HasPipelineInput,
                emit, session, cancellationToken));
        return new CommandResult(plan.CreateEnumerable(output), []);
    }

    private static async Task StreamAsync(
        string executable,
        IReadOnlyList<object?> arguments,
        IAsyncEnumerable<object?> input,
        bool hasPipelineInput,
        Func<object?, ValueTask> emit,
        EvaluationSession session,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = hasPipelineInput,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        if (session.NativeWorkingDirectory is { } workingDirectory)
            startInfo.WorkingDirectory = workingDirectory;
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(Convert.ToString(argument, CultureInfo.InvariantCulture) ?? string.Empty);
        }

        using var process = Process.Start(startInfo) ??
            throw new InvalidOperationException($"Could not start native command '{executable}'.");
        var completed = false;
        using var cancellation = cancellationToken.Register(
            static state => TryKill((Process)state!), process);
        try
        {
            var errors = new List<string>();
            var inputTask = hasPipelineInput
                ? WriteInputAsync(process, input, cancellationToken)
                : Task.CompletedTask;
            var outputTask = ReadOutputAsync(process, emit, cancellationToken);
            var errorTask = ReadErrorsAsync(process, errors, cancellationToken);
            await Task.WhenAll(
                inputTask,
                outputTask,
                errorTask,
                process.WaitForExitAsync(cancellationToken)).ConfigureAwait(false);
            session.SetLastExitCode(process.ExitCode);
            session.CompleteCommandErrors(errors, RuntimeErrorAction.Continue, allowThrow: true);
            completed = true;
        }
        finally
        {
            if (!completed) TryKill(process);
            if (!process.HasExited) await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static async Task WriteInputAsync(
        Process process,
        IAsyncEnumerable<object?> input,
        CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var value in input.WithCancellation(cancellationToken).ConfigureAwait(false))
            {
                await process.StandardInput.WriteLineAsync(
                    Convert.ToString(value, CultureInfo.InvariantCulture).AsMemory(),
                    cancellationToken).ConfigureAwait(false);
            }
        }
        catch (IOException) when (process.HasExited) { }
        finally
        {
            await process.StandardInput.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static async Task ReadOutputAsync(
        Process process,
        Func<object?, ValueTask> emit,
        CancellationToken cancellationToken)
    {
        while (await process.StandardOutput.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            await emit(line).ConfigureAwait(false);
        }
    }

    private static async Task ReadErrorsAsync(
        Process process,
        List<string> errors,
        CancellationToken cancellationToken)
    {
        while (await process.StandardError.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            errors.Add(line);
        }
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException) { }
    }

}
