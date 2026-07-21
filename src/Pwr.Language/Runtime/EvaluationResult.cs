using Pwr.Language.Diagnostics;

namespace Pwr.Language.Runtime;

public sealed record EvaluationResult(
    object? Value,
    IReadOnlyList<Diagnostic> Diagnostics,
    ExecutionEngine Engine = ExecutionEngine.None,
    IReadOnlyList<string>? CommandErrors = null,
    IReadOnlyList<object?>? SuccessOutput = null,
    IReadOnlyList<RuntimeErrorRecord>? StructuredErrors = null)
{
    public bool Succeeded => Diagnostics.Count == 0;

    public IReadOnlyList<string> ErrorOutput => CommandErrors ?? [];

    public IReadOnlyList<RuntimeErrorRecord> ErrorRecords => StructuredErrors ?? [];

    public IReadOnlyList<object?> Output => SuccessOutput ?? (Value is null ? [] : [Value]);
}
