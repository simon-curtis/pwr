namespace Pwr.Language.Semantics;

/// <summary>
/// Supplies environment-specific symbols without coupling the compiler to a
/// host, installed-module set, or language-server presentation layer.
/// </summary>
public interface ISemanticResolver
{
    bool TryResolveType(string name, out TypeSymbol type);

    bool TryResolveVariable(string name, out SemanticSymbolDefinition definition);

    bool TryResolveCommand(
        string name,
        IReadOnlyList<string> arguments,
        out SemanticSymbolDefinition definition);

    bool TryResolveMember(
        TypeSymbol receiverType,
        string memberName,
        out SemanticSymbolDefinition definition);
}
