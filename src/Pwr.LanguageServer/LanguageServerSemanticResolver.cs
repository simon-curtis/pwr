using Pwr.Language.Semantics;

namespace Pwr.LanguageServer;

internal sealed class LanguageServerSemanticResolver : ISemanticResolver
{
    public bool TryResolveType(string name, out TypeSymbol type)
    {
        type = TypeSymbol.Lookup(name) ?? DotNetSymbolCatalog.Resolve(name)!;
        return type is not null;
    }

    public bool TryResolveVariable(string name, out SemanticSymbolDefinition definition)
    {
        if (AutomaticVariableCatalog.TryGet(name, out var variable))
        {
            definition = new SemanticSymbolDefinition(
                variable.Name,
                SemanticSymbolKind.Variable,
                variable.InferenceType,
                variable.DisplayType,
                variable.Description);
            return true;
        }

        definition = null!;
        return false;
    }

    public bool TryResolveCommand(
        string name,
        IReadOnlyList<string> arguments,
        out SemanticSymbolDefinition definition)
    {
        if (!BuiltInCommandCatalog.TryGet(name, out var command))
        {
            definition = null!;
            return false;
        }

        var type = command.InferenceType;
        var displayType = command.OutputType;
        if (name.Equals("Get-ChildItem", StringComparison.OrdinalIgnoreCase))
        {
            if (arguments.Contains("-File", StringComparer.OrdinalIgnoreCase))
            {
                type = TypeSymbol.FileInfo;
                displayType = TypeSymbol.FileInfo.Name;
            }
            else if (arguments.Contains("-Directory", StringComparer.OrdinalIgnoreCase))
            {
                type = TypeSymbol.DirectoryInfo;
                displayType = TypeSymbol.DirectoryInfo.Name;
            }
        }
        else if (type == TypeSymbol.Any &&
            !displayType.Equals("object", StringComparison.OrdinalIgnoreCase) &&
            !displayType.Equals("PSObject", StringComparison.OrdinalIgnoreCase))
        {
            type = TypeSymbol.Lookup(displayType) ?? DotNetSymbolCatalog.Resolve(displayType) ??
                new TypeSymbol(displayType, typeof(object));
        }

        definition = new SemanticSymbolDefinition(
            command.Name,
            SemanticSymbolKind.Command,
            type,
            displayType,
            command.Synopsis,
            command.Module,
            BuiltInCommandCatalog.SelectSyntax(command, arguments),
            DisplayKind: command.Kind);
        return true;
    }

    public bool TryResolveMember(
        TypeSymbol receiverType,
        string memberName,
        out SemanticSymbolDefinition definition)
    {
        if (BuiltInMemberCatalog.TryGet(receiverType.Name, memberName, out var member))
        {
            definition = new SemanticSymbolDefinition(
                member.Name,
                SemanticSymbolKind.Property,
                member.InferenceType,
                member.DisplayType,
                member.Description,
                member.ReceiverType,
                member.Signature);
            return true;
        }

        if (receiverType.ClrType != typeof(object) &&
            DotNetSymbolCatalog.TryGetMember(receiverType, memberName, out var dotNetMember))
        {
            definition = new SemanticSymbolDefinition(
                dotNetMember.Name,
                dotNetMember.Kind.Equals("Method", StringComparison.Ordinal)
                    ? SemanticSymbolKind.Method
                    : SemanticSymbolKind.Property,
                dotNetMember.Type,
                dotNetMember.Type.Name,
                dotNetMember.Description,
                receiverType.Name,
                dotNetMember.Signature,
                dotNetMember.DescriptionProvider);
            return true;
        }

        definition = null!;
        return false;
    }
}
