using Pwr.Language.Semantics;

namespace Pwr.Language.Runtime;

/// <summary>Identifies a runtime scope's role in a session-state hierarchy.</summary>
public enum RuntimeScopeKind : byte
{
    Global,
    Script,
    Module,
    Local,
}

/// <summary>Read-only metadata for one runtime scope.</summary>
public sealed record RuntimeScopeInfo(
    long Id,
    RuntimeScopeKind Kind,
    string Name,
    long? ParentId);

internal sealed class RuntimeScope(
    long id,
    RuntimeScopeKind kind,
    string name,
    RuntimeScope? parent)
{
    public long Id { get; } = id;
    public RuntimeScopeKind Kind { get; } = kind;
    public string Name { get; } = name;
    public RuntimeScope? Parent { get; } = parent;
    public Dictionary<string, VariableState> Variables { get; } =
        new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, SessionFunction> Functions { get; } =
        new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> Aliases { get; } =
        new(StringComparer.OrdinalIgnoreCase);

    public RuntimeScopeInfo ToInfo() => new(Id, Kind, Name, Parent?.Id);

    public bool TryGetVariable(string name, out VariableState state)
    {
        for (var scope = this; scope is not null; scope = scope.Parent)
        {
            if (scope.Variables.TryGetValue(name, out state!)) return true;
        }
        state = null!;
        return false;
    }

    public bool TryGetFunction(string name, out SessionFunction function)
    {
        for (var scope = this; scope is not null; scope = scope.Parent)
        {
            if (scope.Functions.TryGetValue(name, out function!)) return true;
        }
        function = null!;
        return false;
    }
}

internal sealed class ScopeLease(EvaluationSession session, RuntimeScope previous) : IDisposable
{
    private int _disposed;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0) session.RestoreScope(previous);
    }
}

internal sealed class ModulePublicationLease(
    EvaluationSession session,
    RuntimeScope? previous) : IDisposable
{
    private int _disposed;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
            session.RestoreModulePublicationScope(previous);
    }
}
