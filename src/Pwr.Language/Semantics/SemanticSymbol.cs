using Pwr.Language.Text;

namespace Pwr.Language.Semantics;

public enum SemanticSymbolKind
{
    Variable,
    Function,
    Command,
    Property,
    Method,
    Parameter,
}

public sealed class SemanticSymbol(
    string name,
    SemanticSymbolKind kind,
    TypeSymbol type,
    TextSpan? declarationSpan = null,
    string? displayType = null,
    string? description = null,
    string? module = null,
    string? signature = null,
    Func<string?>? descriptionProvider = null,
    string? displayKind = null,
    IReadOnlyList<SemanticSymbol>? parameters = null,
    int? position = null,
    IReadOnlyList<string>? aliases = null,
    bool isMandatory = false)
{
    public string Name { get; } = name;

    public SemanticSymbolKind Kind { get; } = kind;

    public TypeSymbol Type { get; internal set; } = type;

    public TextSpan? DeclarationSpan { get; } = declarationSpan;

    public string DisplayType { get; internal set; } = displayType ?? type.Name;

    public string? Description { get; } = description;

    public string? Module { get; } = module;

    public string? Signature { get; internal set; } = signature;

    public Func<string?>? DescriptionProvider { get; } = descriptionProvider;

    public string? DisplayKind { get; } = displayKind;

    public IReadOnlyList<SemanticSymbol> Parameters { get; } = parameters ?? [];

    public int? Position { get; } = position;

    public IReadOnlyList<string> Aliases { get; } = aliases ?? [];

    public bool IsMandatory { get; } = isMandatory;
}

public sealed record SemanticSymbolDefinition(
    string Name,
    SemanticSymbolKind Kind,
    TypeSymbol Type,
    string? DisplayType = null,
    string? Description = null,
    string? Module = null,
    string? Signature = null,
    Func<string?>? DescriptionProvider = null,
    string? DisplayKind = null,
    IReadOnlyList<SemanticSymbol>? Parameters = null);
