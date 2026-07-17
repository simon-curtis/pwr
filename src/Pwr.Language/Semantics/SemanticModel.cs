using System.Collections.Concurrent;
using Pwr.Language.Diagnostics;
using Pwr.Language.Semantics.Flow;
using Pwr.Language.Syntax;
using Pwr.Language.Syntax.Statements;
using Pwr.Language.Text;

namespace Pwr.Language.Semantics;

public enum SemanticOccurrenceRole
{
    Declaration,
    Write,
    Read,
    Argument,
}

public readonly record struct TypeInfo(TypeSymbol Type);

public readonly record struct SymbolInfo(SemanticSymbol? Symbol);

public sealed record SemanticOccurrence(
    SemanticSymbol Symbol,
    TextSpan Span,
    TypeSymbol Type,
    SemanticOccurrenceRole Role,
    int ScopeDepth = 0);

/// <summary>
/// Immutable, source-oriented semantic information for one syntax tree. A
/// model remains queryable when syntax or binding diagnostics are present.
/// </summary>
public sealed class SemanticModel
{
    private readonly IReadOnlyDictionary<SyntaxNode, TypeSymbol> _types;
    private readonly IReadOnlyDictionary<SyntaxNode, SemanticSymbol> _symbols;
    private readonly IReadOnlyDictionary<SemanticSymbol, FunctionDeclarationSyntax> _controlFlowSources;
    private ConcurrentDictionary<SemanticSymbol, ControlFlowGraph>? _controlFlowGraphs;

    internal SemanticModel(
        IReadOnlyDictionary<SyntaxNode, TypeSymbol> types,
        IReadOnlyDictionary<SyntaxNode, SemanticSymbol> symbols,
        IReadOnlyList<SemanticOccurrence> occurrences,
        IReadOnlyDictionary<string, TypeSymbol> variables,
        IReadOnlyList<Diagnostic> diagnostics,
        IReadOnlyDictionary<SemanticSymbol, FunctionDeclarationSyntax> controlFlowSources)
    {
        _types = types;
        _symbols = symbols;
        Occurrences = occurrences;
        Variables = variables;
        Diagnostics = diagnostics;
        _controlFlowSources = controlFlowSources;
    }

    public IReadOnlyList<SemanticOccurrence> Occurrences { get; }

    public IReadOnlyDictionary<string, TypeSymbol> Variables { get; }

    public IReadOnlyList<Diagnostic> Diagnostics { get; }

    public IReadOnlyList<ControlFlowGraph> ControlFlowGraphs =>
        _controlFlowSources.Keys.Select(function => GetControlFlowGraph(function)!).ToArray();

    public TypeInfo GetTypeInfo(SyntaxNode node) =>
        new(_types.TryGetValue(node, out var type) ? type : TypeSymbol.Error);

    public SymbolInfo GetSymbolInfo(SyntaxNode node) =>
        new(_symbols.TryGetValue(node, out var symbol) ? symbol : null);

    public SemanticSymbol? GetDeclaredSymbol(SyntaxNode node) =>
        _symbols.TryGetValue(node, out var symbol) &&
        symbol.DeclarationSpan is { } declaration &&
        (declaration == node.Span ||
         node.Kind is SyntaxKind.LetStatement or SyntaxKind.AssignmentStatement or
             SyntaxKind.FunctionDeclaration or SyntaxKind.Parameter &&
         node.Span.Start <= declaration.Start && node.Span.End >= declaration.End)
            ? symbol
            : null;

    public IReadOnlyList<SemanticOccurrence> FindReferences(SemanticSymbol symbol) =>
        Occurrences.Where(occurrence => ReferenceEquals(occurrence.Symbol, symbol)).ToArray();

    public ControlFlowGraph? GetControlFlowGraph(SemanticSymbol function)
    {
        if (!_controlFlowSources.TryGetValue(function, out var syntax))
        {
            return null;
        }

        var cache = _controlFlowGraphs;
        if (cache is null)
        {
            var created = new ConcurrentDictionary<SemanticSymbol, ControlFlowGraph>(
                ReferenceEqualityComparer.Instance);
            cache = Interlocked.CompareExchange(ref _controlFlowGraphs, created, null) ?? created;
        }

        return cache.GetOrAdd(
            function,
            static (symbol, declaration) => ControlFlowGraph.Create(declaration, symbol),
            syntax);
    }
}
