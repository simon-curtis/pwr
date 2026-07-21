namespace Pwr.Language.Runtime;

internal sealed class ScriptThrowException : Exception
{
    private ScriptThrowException(RuntimeErrorRecord errorRecord, ErrorTerminationKind terminationKind)
        : base(errorRecord.Message, errorRecord.Exception)
    {
        ErrorRecord = errorRecord;
        TerminationKind = terminationKind;
    }

    public ScriptThrowException(object? value)
        : this(RuntimeErrorRecord.FromThrow(value), ErrorTerminationKind.Script)
    {
    }

    public RuntimeErrorRecord ErrorRecord { get; }

    public ErrorTerminationKind TerminationKind { get; }

    public object? Value => ErrorRecord.TargetObject;

    public Type CatchType => ErrorRecord.Exception.GetType();

    public bool IsRecorded { get; private set; }

    public void MarkRecorded() => IsRecorded = true;

    public static ScriptThrowException FromRuntime(Exception exception) => new(
        RuntimeErrorRecord.FromException(exception), ErrorTerminationKind.Statement);

    public static ScriptThrowException FromError(
        RuntimeErrorRecord errorRecord,
        ErrorTerminationKind terminationKind) => new(errorRecord, terminationKind);

    public static string Format(object? value) => RuntimeErrorRecord.FromThrow(value).Message;
}
