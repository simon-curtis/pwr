using System.Reflection;
using Pwr.Language.Semantics;

namespace Pwr.LanguageServer;

internal sealed record DotNetMemberDefinition(
    string Name,
    TypeSymbol Type,
    string Kind,
    string Signature,
    string Description,
    Func<string?> DescriptionProvider);

internal static class DotNetSymbolCatalog
{
    private static readonly Dictionary<string, Type> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["bool"] = typeof(bool),
        ["byte"] = typeof(byte),
        ["char"] = typeof(char),
        ["datetime"] = typeof(DateTime),
        ["decimal"] = typeof(decimal),
        ["double"] = typeof(double),
        ["float"] = typeof(float),
        ["guid"] = typeof(Guid),
        ["hashtable"] = typeof(System.Collections.Hashtable),
        ["int"] = typeof(int),
        ["long"] = typeof(long),
        ["object"] = typeof(object),
        ["ordered"] = typeof(System.Collections.Specialized.OrderedDictionary),
        ["ordereddictionary"] = typeof(System.Collections.Specialized.OrderedDictionary),
        ["sbyte"] = typeof(sbyte),
        ["short"] = typeof(short),
        ["single"] = typeof(float),
        ["string"] = typeof(string),
        ["type"] = typeof(Type),
        ["uint"] = typeof(uint),
        ["ulong"] = typeof(ulong),
        ["ushort"] = typeof(ushort),
        ["void"] = typeof(void),
        ["System.Boolean"] = typeof(bool),
        ["System.Int64"] = typeof(long),
        ["System.Object"] = typeof(object),
        ["System.String"] = typeof(string),
    };

    public static TypeSymbol? Resolve(string powerShellTypeName)
    {
        var normalized = powerShellTypeName.Replace(" ", string.Empty, StringComparison.Ordinal);
        return TryResolveClrType(normalized, out var type) ? CreateTypeSymbol(type) : null;
    }

    public static bool TryGetMember(
        TypeSymbol receiver,
        string memberName,
        out DotNetMemberDefinition definition,
        bool staticOnly = false)
    {
        var flags = BindingFlags.Public | BindingFlags.Static | BindingFlags.IgnoreCase;
        if (!staticOnly) flags |= BindingFlags.Instance;
        var property = receiver.ClrType.GetProperty(memberName, flags);
        if (property is not null)
        {
            var propertyType = CreateTypeSymbol(property.PropertyType);
            definition = new DotNetMemberDefinition(
                property.Name,
                propertyType,
                "Property",
                $"{property.Name}: {propertyType.Name} {{ get;{(property.CanWrite ? " set;" : string.Empty)} }}",
                $"Imported .NET property on `{receiver.ClrType.FullName}`.",
                () => DotNetDocumentationCatalog.GetDescription(property));
            return true;
        }

        var methods = receiver.ClrType.GetMethods(flags)
            .Where(method => method.Name.Equals(memberName, StringComparison.OrdinalIgnoreCase))
            .Where(IsPowerShellInvocable)
            .OrderBy(method => GetInheritanceDistance(receiver.ClrType, method.DeclaringType))
            .ThenBy(method => method.GetParameters().Length)
            .ThenBy(method => method.ToString(), StringComparer.Ordinal)
            .ToArray();
        if (methods.Length == 0)
        {
            definition = null!;
            return false;
        }

        var method = methods[0];
        var returnType = CreateTypeSymbol(method.ReturnType);
        var parameters = string.Join(", ", method.GetParameters().Select(parameter =>
            $"{CreateTypeSymbol(parameter.ParameterType).Name} {parameter.Name}"));
        var overloads = methods.Length > 1 ? $" (+{methods.Length - 1} overloads)" : string.Empty;
        definition = new DotNetMemberDefinition(
            method.Name,
            returnType,
            "Method",
            $"{returnType.Name} {method.Name}({parameters}){overloads}",
            $"Imported .NET method on `{receiver.ClrType.FullName}`.",
            () => DotNetDocumentationCatalog.GetDescription(method));
        return true;
    }

    private static bool IsPowerShellInvocable(MethodInfo method) =>
        !method.ReturnType.IsByRefLike &&
        method.GetParameters().All(parameter => !parameter.ParameterType.IsByRefLike);

    private static int GetInheritanceDistance(Type receiver, Type? declaringType)
    {
        var distance = 0;
        for (var current = receiver; current is not null; current = current.BaseType)
        {
            if (current == declaringType) return distance;
            distance++;
        }

        return int.MaxValue;
    }

    private static bool TryResolveClrType(string name, out Type type)
    {
        if (Aliases.TryGetValue(name, out type!)) return true;

        if (name.EndsWith("[]", StringComparison.Ordinal) &&
            TryResolveClrType(name[..^2], out var elementType))
        {
            type = elementType.MakeArrayType();
            return true;
        }

        var genericStart = name.IndexOf('[');
        if (genericStart > 0 && name.EndsWith(']'))
        {
            var arguments = SplitGenericArguments(name.AsSpan(genericStart + 1, name.Length - genericStart - 2));
            var resolvedArguments = new Type[arguments.Count];
            for (var index = 0; index < arguments.Count; index++)
            {
                if (!TryResolveClrType(arguments[index], out resolvedArguments[index]!))
                {
                    type = null!;
                    return false;
                }
            }

            if (TryFindType($"{name[..genericStart]}`{resolvedArguments.Length}", out var genericType))
            {
                type = genericType.MakeGenericType(resolvedArguments);
                return true;
            }
        }

        return TryFindType(name, out type!);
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

    private static bool TryFindType(string name, out Type type)
    {
        type = Type.GetType(name, throwOnError: false, ignoreCase: true)!;
        if (type is not null) return true;

        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            type = assembly.GetType(name, throwOnError: false, ignoreCase: true)!;
            if (type is not null) return true;
        }

        var typeNameEnd = name.LastIndexOf('.');
        if (typeNameEnd <= 0) return false;

        var assemblyName = name[..typeNameEnd];
        while (assemblyName.Contains('.', StringComparison.Ordinal))
        {
            foreach (var directory in GetAssemblySearchDirectories())
            {
                var path = Path.Combine(directory, $"{assemblyName}.dll");
                if (!File.Exists(path)) continue;

                try
                {
                    var assembly = Assembly.LoadFrom(path);
                    type = assembly.GetType(name, throwOnError: false, ignoreCase: true)!;
                    if (type is not null) return true;
                }
                catch (BadImageFormatException)
                {
                    // The candidate is not a managed assembly for this process architecture.
                }
                catch (FileLoadException)
                {
                    // Continue through the remaining trusted runtime and PATH candidates.
                }
            }

            assemblyName = assemblyName[..assemblyName.LastIndexOf('.')];
        }

        return false;
    }

    private static IEnumerable<string> GetAssemblySearchDirectories()
    {
        yield return AppContext.BaseDirectory;
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            yield return directory;
        }
    }

    private static TypeSymbol CreateTypeSymbol(Type type)
    {
        if (type == typeof(string)) return TypeSymbol.String;
        if (type == typeof(bool)) return TypeSymbol.Bool;
        if (type == typeof(long) || type == typeof(int)) return TypeSymbol.Int;
        if (type == typeof(double)) return TypeSymbol.Double;
        if (type == typeof(void)) return TypeSymbol.Void;
        if (type == typeof(System.Collections.Hashtable)) return TypeSymbol.Hashtable;
        if (type == typeof(System.Collections.Specialized.OrderedDictionary))
        {
            return TypeSymbol.OrderedDictionary;
        }

        TypeSymbol? elementType = null;
        if (type.IsArray)
        {
            elementType = CreateTypeSymbol(type.GetElementType()!);
        }
        else
        {
            var enumerable = type.GetInterfaces().Append(type).FirstOrDefault(candidate =>
                candidate.IsGenericType &&
                candidate.GetGenericTypeDefinition() == typeof(IEnumerable<>));
            if (enumerable is not null)
            {
                elementType = CreateTypeSymbol(enumerable.GetGenericArguments()[0]);
            }
        }

        return new TypeSymbol(GetDisplayName(type), type, ElementType: elementType);
    }

    private static string GetDisplayName(Type type)
    {
        if (type == typeof(object)) return "object";
        if (type == typeof(string)) return "string";
        if (type == typeof(bool)) return "bool";
        if (type == typeof(int)) return "int";
        if (type == typeof(long)) return "long";
        if (type == typeof(void)) return "void";
        if (type.IsArray) return $"{GetDisplayName(type.GetElementType()!)}[]";
        if (!type.IsGenericType) return type.Name;

        var name = type.Name;
        var tick = name.IndexOf('`');
        if (tick >= 0) name = name[..tick];
        return $"{name}[{string.Join(", ", type.GetGenericArguments().Select(GetDisplayName))}]";
    }
}
