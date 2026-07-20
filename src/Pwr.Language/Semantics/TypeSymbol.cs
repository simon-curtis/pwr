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
    public static TypeSymbol Error { get; } = new("<error>", typeof(object));

    public static TypeSymbol? Lookup(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var builtIn = name.ToLowerInvariant() switch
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
        return builtIn ?? ResolveClrType(name.Replace(" ", string.Empty, StringComparison.Ordinal));
    }

    private static TypeSymbol? ResolveClrType(string name)
    {
        if (name.EndsWith("[]", StringComparison.Ordinal) &&
            Lookup(name[..^2]) is { } element)
        {
            return CreateClrTypeSymbol(element.ClrType.MakeArrayType());
        }

        var genericStart = name.IndexOf('[');
        if (genericStart > 0 && name.EndsWith(']'))
        {
            var argumentNames = SplitGenericArguments(
                name.AsSpan(genericStart + 1, name.Length - genericStart - 2));
            var arguments = new Type[argumentNames.Count];
            for (var index = 0; index < arguments.Length; index++)
            {
                var argument = Lookup(argumentNames[index]);
                if (argument is null)
                {
                    return null;
                }
                arguments[index] = argument.ClrType;
            }

            var generic = FindClrType($"{name[..genericStart]}`{arguments.Length}");
            if (generic is not null)
            {
                return CreateClrTypeSymbol(generic.MakeGenericType(arguments));
            }
        }

        var type = FindClrType(name);
        return type is null ? null : CreateClrTypeSymbol(type);
    }

    private static Type? FindClrType(string name)
    {
        var type = Type.GetType(name, throwOnError: false, ignoreCase: true);
        if (type is not null)
        {
            return type;
        }

        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            type = assembly.GetType(name, throwOnError: false, ignoreCase: true);
            if (type is not null)
            {
                return type;
            }
        }
        return null;
    }

    private static List<string> SplitGenericArguments(ReadOnlySpan<char> arguments)
    {
        var result = new List<string>();
        var depth = 0;
        var start = 0;
        for (var index = 0; index < arguments.Length; index++)
        {
            if (arguments[index] == '[') depth++;
            else if (arguments[index] == ']') depth--;
            else if (arguments[index] == ',' && depth == 0)
            {
                result.Add(arguments[start..index].ToString());
                start = index + 1;
            }
        }
        result.Add(arguments[start..].ToString());
        return result;
    }

    private static TypeSymbol CreateClrTypeSymbol(Type type)
    {
        if (type == typeof(object)) return new TypeSymbol("object", typeof(object));
        if (type == typeof(string)) return String;
        if (type == typeof(bool)) return Bool;
        if (type == typeof(int) || type == typeof(long)) return Int;
        if (type == typeof(double)) return Double;
        if (type == typeof(void)) return Void;
        var elementType = type.IsArray
            ? CreateClrTypeSymbol(type.GetElementType()!)
            : type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>)
                ? CreateClrTypeSymbol(type.GetGenericArguments()[0])
                : null;
        var displayName = type.IsGenericType
            ? $"{type.Name[..type.Name.IndexOf('`')]}[{string.Join(", ", type.GetGenericArguments().Select(argument => CreateClrTypeSymbol(argument).Name))}]"
            : type.Name;
        return new TypeSymbol(displayName, type, ElementType: elementType);
    }
}
