using Pwr.Language.Semantics;

namespace Pwr.Language.Runtime;

public sealed class EvaluationSession
{
    internal Dictionary<string, VariableState> Variables { get; } = new(StringComparer.OrdinalIgnoreCase);
}

internal sealed record VariableState(TypeSymbol Type, bool IsExplicitlyTyped, object? Value);
