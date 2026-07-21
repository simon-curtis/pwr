using System.Diagnostics;
using System.Globalization;
using Pwr.Language.Semantics;

namespace Pwr.Language.Runtime;

/// <summary>Inputs supplied to a session command.</summary>
public sealed record CommandContext(
    /// <summary>Values in source order, excluding parameter-name tokens.</summary>
    IReadOnlyList<object?> Arguments,
    /// <summary>Values keyed by canonical parameter name, using case-insensitive lookup.</summary>
    IReadOnlyDictionary<string, object?> BoundParameters,
    /// <summary>The lazily enumerated success output from the preceding pipeline stage.</summary>
    IEnumerable<object?> PipelineInput,
    /// <summary>Whether the command was invoked as a downstream pipeline stage.</summary>
    bool HasPipelineInput,
    /// <summary>The evaluation session's cancellation token.</summary>
    CancellationToken CancellationToken);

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

/// <summary>Describes a parameter accepted by a registered command.</summary>
/// <param name="Name">The parameter name, with or without a leading dollar sign.</param>
/// <param name="Type">The semantic and runtime conversion type. Switch parameters bind presence to true.</param>
/// <param name="Position">A non-negative positional index, or -1 for a named-only parameter.</param>
/// <param name="Mandatory">Whether callers must supply the parameter.</param>
/// <param name="Aliases">Optional case-insensitive alternative names, without a leading dash.</param>
public sealed record CommandParameter(
    string Name,
    TypeSymbol Type,
    int Position = -1,
    bool Mandatory = false,
    IReadOnlyList<string>? Aliases = null);

internal sealed record RuntimeCommand(
    string Name,
    TypeSymbol OutputType,
    CommandHandler Handler,
    string Module,
    IReadOnlyList<CommandParameter> Parameters);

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
