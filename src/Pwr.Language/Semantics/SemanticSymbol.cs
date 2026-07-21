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
    bool isMandatory = false,
    IReadOnlyList<ParameterSetMetadata>? parameterSets = null,
    string? defaultParameterSetName = null,
    bool valueFromPipeline = false,
    bool valueFromPipelineByPropertyName = false,
    IReadOnlyList<ParameterValidationMetadata>? validations = null)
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

    public IReadOnlyList<ParameterSetMetadata> ParameterSets { get; } = parameterSets ?? [];

    public string? DefaultParameterSetName { get; } = defaultParameterSetName;

    public bool ValueFromPipeline { get; } = valueFromPipeline;

    public bool ValueFromPipelineByPropertyName { get; } = valueFromPipelineByPropertyName;

    public IReadOnlyList<ParameterValidationMetadata> Validations { get; } = validations ?? [];
}

/// <summary>The declarative parameter validations supported by the PWR runtime.</summary>
public enum ParameterValidationKind
{
    NotNull,
    NotNullOrEmpty,
    Range,
    Set,
    Pattern,
    Length,
    Count,
}

/// <summary>Describes one validation applied to a caller-supplied parameter value.</summary>
/// <param name="Kind">The validation operation.</param>
/// <param name="Arguments">Constant operands declared by the validation attribute.</param>
public sealed record ParameterValidationMetadata(
    ParameterValidationKind Kind,
    IReadOnlyList<object?> Arguments);

/// <summary>Describes one parameter's membership and mandatory state in a named parameter set.</summary>
/// <param name="Name">The case-insensitive set name.</param>
/// <param name="IsMandatory">Whether the parameter is mandatory when the set is selected.</param>
/// <param name="ValueFromPipeline">Whether this parameter accepts the whole pipeline record in this set.</param>
/// <param name="ValueFromPipelineByPropertyName">Whether this parameter accepts a matching record property in this set.</param>
public sealed record ParameterSetMetadata(
    string Name,
    bool IsMandatory = false,
    bool ValueFromPipeline = false,
    bool ValueFromPipelineByPropertyName = false);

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
    IReadOnlyList<SemanticSymbol>? Parameters = null,
    string? DefaultParameterSetName = null);
