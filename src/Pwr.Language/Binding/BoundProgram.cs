using Pwr.Language.Diagnostics;

namespace Pwr.Language.Binding;

internal sealed record BoundProgram(
    IReadOnlyList<BoundStatement> Statements,
    IReadOnlyList<Diagnostic> Diagnostics);
