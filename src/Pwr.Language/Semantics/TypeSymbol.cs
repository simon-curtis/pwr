namespace Pwr.Language.Semantics;

public sealed record TypeSymbol(string Name, Type ClrType)
{
    public static TypeSymbol Any { get; } = new("any", typeof(object));
    public static TypeSymbol Bool { get; } = new("bool", typeof(bool));
    public static TypeSymbol Int { get; } = new("int", typeof(long));
    public static TypeSymbol String { get; } = new("string", typeof(string));
    public static TypeSymbol Null { get; } = new("null", typeof(object));
    internal static TypeSymbol Error { get; } = new("<error>", typeof(object));

    public static TypeSymbol? Lookup(string name) => name.ToLowerInvariant() switch
    {
        "any" or "object" => Any,
        "bool" or "boolean" => Bool,
        "int" or "int64" or "long" => Int,
        "string" => String,
        _ => null,
    };
}
