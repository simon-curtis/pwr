using System.Collections.Frozen;
using Pwr.Language.Semantics;

namespace Pwr.LanguageServer;

internal sealed record BuiltInMemberDefinition(
    string ReceiverType,
    string Name,
    TypeSymbol InferenceType,
    string DisplayType,
    string Description,
    bool IsReadOnly = true)
{
    public string Signature =>
        $"{ReceiverType}.{Name} {{ {(IsReadOnly ? "get;" : "get; set;")} }}";
}

internal static class BuiltInMemberCatalog
{
    private static readonly FrozenDictionary<string, BuiltInMemberDefinition> Members =
        new BuiltInMemberDefinition[]
        {
            new("PathInfo", "Path", TypeSymbol.String, "string",
                "Gets the PowerShell path represented by this PathInfo object."),
            new("PathInfo", "ProviderPath", TypeSymbol.String, "string",
                "Gets the provider-internal path for the PowerShell path represented by this PathInfo object."),
            new("PathInfo", "Drive", TypeSymbol.Any, "PSDriveInfo",
                "Gets the PowerShell drive containing this path."),
            new("PathInfo", "Provider", TypeSymbol.Any, "ProviderInfo",
                "Gets the PowerShell provider containing this path."),
            new("FileInfo", "Name", TypeSymbol.String, "string", "Gets the name of the file."),
            new("FileInfo", "FullName", TypeSymbol.String, "string", "Gets the fully qualified path of the file."),
            new("FileInfo", "Extension", TypeSymbol.String, "string", "Gets the file extension."),
            new("DirectoryInfo", "Name", TypeSymbol.String, "string", "Gets the name of the directory."),
            new("DirectoryInfo", "FullName", TypeSymbol.String, "string", "Gets the full path of the directory."),
        }.ToFrozenDictionary(
            member => CreateKey(member.ReceiverType, member.Name),
            StringComparer.OrdinalIgnoreCase);

    public static bool TryGet(
        string receiverType,
        string memberName,
        out BuiltInMemberDefinition definition) =>
        Members.TryGetValue(CreateKey(receiverType, memberName), out definition!);

    private static string CreateKey(string receiverType, string memberName) =>
        string.Concat(receiverType, ".", memberName);
}
