using Pwr.Language.Diagnostics;

namespace Pwr.Language.Runtime;

public sealed record EvaluationResult(object? Value, IReadOnlyList<Diagnostic> Diagnostics)
{
    public bool Succeeded => Diagnostics.Count == 0;
}
