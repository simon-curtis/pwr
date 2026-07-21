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
    int ExitCode = 0)
{
    public static CommandResult FromOutput(params object?[] output) => new(output, []);
}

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
    CommandHandler Handler,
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
        var errors = new List<string>();
        return new CommandResult(EnumerateOutput(executable, context, session, errors), errors);
    }

    private static IEnumerable<object?> EnumerateOutput(
        string executable,
        CommandContext context,
        EvaluationSession session,
        List<string> errors)
    {
        var startInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = context.HasPipelineInput,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in context.Arguments)
        {
            startInfo.ArgumentList.Add(Convert.ToString(argument, CultureInfo.InvariantCulture) ?? string.Empty);
        }

        using var process = Process.Start(startInfo) ??
            throw new InvalidOperationException($"Could not start native command '{executable}'.");
        var standardError = process.StandardError.ReadToEndAsync();
        var input = context.HasPipelineInput
            ? Task.Run(() => WriteInput(process, context))
            : Task.CompletedTask;
        var completed = false;
        using var cancellation = context.CancellationToken.Register(
            static state => TryKill((Process)state!), process);
        try
        {
            while (process.StandardOutput.ReadLine() is { } line)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                yield return line;
            }
            input.GetAwaiter().GetResult();
            process.WaitForExitAsync(context.CancellationToken).GetAwaiter().GetResult();
            errors.AddRange(SplitLines(standardError.GetAwaiter().GetResult()));
            session.SetLastExitCode(process.ExitCode);
            completed = true;
        }
        finally
        {
            if (!completed) TryKill(process);
            if (!process.HasExited) process.WaitForExit();
            if (!completed)
            {
                ObserveCleanup(input);
                ObserveCleanup(standardError);
            }
        }
    }

    private static void WriteInput(Process process, CommandContext context)
    {
        try
        {
            foreach (var value in context.PipelineInput)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                process.StandardInput.WriteLine(Convert.ToString(value, CultureInfo.InvariantCulture));
            }
        }
        finally
        {
            process.StandardInput.Close();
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

    private static void ObserveCleanup(Task task)
    {
        try
        {
            task.GetAwaiter().GetResult();
        }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
        catch (OperationCanceledException) { }
    }

    private static string[] SplitLines(string text) => text
        .Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries);
}
