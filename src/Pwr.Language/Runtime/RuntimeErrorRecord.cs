namespace Pwr.Language.Runtime;

/// <summary>Classifies an error independently from its display text.</summary>
public enum RuntimeErrorCategory
{
    NotSpecified,
    InvalidArgument,
    InvalidData,
    InvalidOperation,
    ObjectNotFound,
    OperationStopped,
}

/// <summary>Structured error information exposed to catch blocks and hosts.</summary>
public sealed record RuntimeErrorRecord(
    Exception Exception,
    string FullyQualifiedErrorId,
    RuntimeErrorCategory Category,
    object? TargetObject = null)
{
    public string Message => Exception.Message;

    public override string ToString() => Message;

    internal static RuntimeErrorRecord FromThrow(object? value)
    {
        var exception = value as Exception ?? new PowerShellRuntimeException(
            value?.ToString() ?? "Script terminated by throw.");
        return new RuntimeErrorRecord(
            exception,
            value?.ToString() ?? "ScriptHalted",
            RuntimeErrorCategory.OperationStopped,
            value);
    }

    internal static RuntimeErrorRecord FromException(
        Exception exception,
        string? fullyQualifiedErrorId = null,
        RuntimeErrorCategory? category = null,
        object? targetObject = null) => new(
            exception,
            fullyQualifiedErrorId ?? exception.GetType().Name,
            category ?? Classify(exception),
            targetObject);

    internal static RuntimeErrorRecord FromMessage(string message) => new(
        new PowerShellRuntimeException(message),
        "RuntimeError",
        RuntimeErrorCategory.NotSpecified);

    private static RuntimeErrorCategory Classify(Exception exception) => exception switch
    {
        ArgumentException or FormatException or InvalidCastException => RuntimeErrorCategory.InvalidArgument,
        KeyNotFoundException or FileNotFoundException or DirectoryNotFoundException =>
            RuntimeErrorCategory.ObjectNotFound,
        InvalidDataException => RuntimeErrorCategory.InvalidData,
        InvalidOperationException or ArithmeticException => RuntimeErrorCategory.InvalidOperation,
        _ => RuntimeErrorCategory.NotSpecified,
    };
}

/// <summary>Represents a PowerShell script/runtime error not backed by a more specific CLR exception.</summary>
public sealed class PowerShellRuntimeException(string message) : Exception(message);

internal enum ErrorTerminationKind : byte
{
    Statement,
    Script,
}

internal static class RuntimeErrorFactory
{
    public static bool IsCatchable(Exception exception) => exception is not (
        OperationCanceledException or StackOverflowException or OutOfMemoryException or
        AccessViolationException or AppDomainUnloadedException);

    public static ScriptThrowException Binding(string message) => ScriptThrowException.FromError(
        RuntimeErrorRecord.FromException(
            new ArgumentException(message),
            "ParameterBindingException",
            RuntimeErrorCategory.InvalidArgument),
        ErrorTerminationKind.Statement);

    public static ScriptThrowException InvalidOperation(string message) => ScriptThrowException.FromError(
        RuntimeErrorRecord.FromException(
            new InvalidOperationException(message),
            "InvalidOperation",
            RuntimeErrorCategory.InvalidOperation),
        ErrorTerminationKind.Statement);

    public static ScriptThrowException CommandNotFound(string message) => ScriptThrowException.FromError(
        RuntimeErrorRecord.FromException(
            new InvalidOperationException(message),
            "CommandNotFoundException",
            RuntimeErrorCategory.ObjectNotFound),
        ErrorTerminationKind.Statement);
}
