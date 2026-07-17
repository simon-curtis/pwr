using Pwr.Language.Diagnostics;

namespace Pwr.Language.Binding;

/// <summary>A compact, syntax-independent semantic representation of a script.</summary>
public sealed record BoundProgram(
    IReadOnlyList<BoundStatement> Statements,
    IReadOnlyList<Diagnostic> Diagnostics);
