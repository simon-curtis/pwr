namespace Pwr.Language.Semantics;

public sealed record TypePropertySymbol(string Name, TypeSymbol Type, bool IsOptional);

public sealed record TypeSymbol(
    string Name,
    Type ClrType,
    IReadOnlyList<TypePropertySymbol>? Properties = null,
    TypeSymbol? ElementType = null)
{
    public static TypeSymbol Any { get; } = new("any", typeof(object));
    public static TypeSymbol Bool { get; } = new("bool", typeof(bool));
    public static TypeSymbol Int { get; } = new("int", typeof(long));
    public static TypeSymbol Double { get; } = new("double", typeof(double));
    public static TypeSymbol String { get; } = new("string", typeof(string));
    public static TypeSymbol Switch { get; } = new("switch", typeof(bool));
    public static TypeSymbol StringArray { get; } = new("string[]", typeof(string[]), ElementType: String);
    public static TypeSymbol FileInfo { get; } = new("FileInfo", typeof(FileInfo));
    public static TypeSymbol FileInfoArray { get; } = new("FileInfo[]", typeof(FileInfo[]), ElementType: FileInfo);
    public static TypeSymbol DirectoryInfo { get; } = new("DirectoryInfo", typeof(DirectoryInfo));
    public static TypeSymbol Null { get; } = new("null", typeof(object));
    public static TypeSymbol Void { get; } = new("void", typeof(void));
    public static TypeSymbol Hashtable { get; } = new("hashtable", typeof(System.Collections.Hashtable));
    public static TypeSymbol OrderedDictionary { get; } = new(
        "OrderedDictionary",
        typeof(System.Collections.Specialized.OrderedDictionary));
    internal static TypeSymbol Error { get; } = new("<error>", typeof(object));

    public static TypeSymbol? Lookup(string name) => name.ToLowerInvariant() switch
    {
        "any" or "object" => Any,
        "bool" or "boolean" => Bool,
        "int" or "int64" or "long" => Int,
        "double" => Double,
        "string" => String,
        "switch" or "switchparameter" => Switch,
        "string[]" => StringArray,
        "fileinfo" => FileInfo,
        "fileinfo[]" => FileInfoArray,
        "directoryinfo" => DirectoryInfo,
        "void" => Void,
        "hashtable" => Hashtable,
        "ordereddictionary" or "ordered" => OrderedDictionary,
        _ => null,
    };
}
