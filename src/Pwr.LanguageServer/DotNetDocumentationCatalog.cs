using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Xml.Linq;

namespace Pwr.LanguageServer;

internal static class DotNetDocumentationCatalog
{
    private static readonly ConcurrentDictionary<Assembly, Lazy<Dictionary<string, string>>> Documents = new();

    public static string? GetDescription(MemberInfo member)
    {
        var memberId = GetMemberId(member);
        if (memberId is null || member.DeclaringType is null) return null;

        var documents = Documents.GetOrAdd(
            member.DeclaringType.Assembly,
            assembly => new Lazy<Dictionary<string, string>>(
                () => LoadDocumentation(assembly),
                LazyThreadSafetyMode.ExecutionAndPublication));
        return documents.Value.GetValueOrDefault(memberId);
    }

    private static Dictionary<string, string> LoadDocumentation(Assembly assembly)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var path in FindDocumentationFiles(assembly))
        {
            try
            {
                var document = XDocument.Load(path, LoadOptions.None);
                foreach (var member in document.Root?.Element("members")?.Elements("member") ?? [])
                {
                    var name = member.Attribute("name")?.Value;
                    var summary = member.Element("summary");
                    if (name is null || summary is null) continue;

                    var description = NormalizeWhitespace(Render(summary.Nodes()));
                    if (description.Length > 0) result.TryAdd(name, description);
                }
            }
            catch (IOException)
            {
                // Documentation is optional; another candidate or the reflection fallback remains available.
            }
            catch (UnauthorizedAccessException)
            {
                // Documentation is optional; another candidate or the reflection fallback remains available.
            }
            catch (System.Xml.XmlException)
            {
                // Ignore a malformed optional documentation file.
            }
        }

        return result;
    }

    private static IEnumerable<string> FindDocumentationFiles(Assembly assembly)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var assemblyName = assembly.GetName().Name;
        if (assemblyName is null) yield break;

        if (!string.IsNullOrEmpty(assembly.Location))
        {
            var adjacent = Path.ChangeExtension(assembly.Location, ".xml");
            if (File.Exists(adjacent) && seen.Add(adjacent)) yield return adjacent;
        }

        foreach (var path in FindNuGetDocumentation(assembly, assemblyName))
        {
            if (seen.Add(path)) yield return path;
        }

        foreach (var path in FindReferencePackDocumentation(assemblyName))
        {
            if (seen.Add(path)) yield return path;
        }
    }

    private static IEnumerable<string> FindNuGetDocumentation(Assembly assembly, string assemblyName)
    {
        var packageRoot = Environment.GetEnvironmentVariable("NUGET_PACKAGES");
        if (string.IsNullOrWhiteSpace(packageRoot))
        {
            packageRoot = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".nuget",
                "packages");
        }

        var packageDirectory = Path.Combine(packageRoot, assemblyName.ToLowerInvariant());
        if (!Directory.Exists(packageDirectory)) yield break;

        var productVersion = string.IsNullOrEmpty(assembly.Location)
            ? null
            : FileVersionInfo.GetVersionInfo(assembly.Location).ProductVersion?.Split('+')[0];
        var versions = Directory.EnumerateDirectories(packageDirectory)
            .Select(path => new { Path = path, Name = Path.GetFileName(path) })
            .OrderByDescending(version => version.Name.Equals(productVersion, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(version => ParseVersion(version.Name))
            .Take(3);
        foreach (var version in versions)
        {
            var documentation = Directory.EnumerateFiles(
                    version.Path,
                    $"{assemblyName}.xml",
                    SearchOption.AllDirectories)
                .Where(path => IsFrameworkDirectory(Path.GetFileName(Path.GetDirectoryName(path))))
                .OrderBy(path => path.Contains($"{Path.DirectorySeparatorChar}lib{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenByDescending(path => ParseFrameworkVersion(Path.GetFileName(Path.GetDirectoryName(path))))
                .FirstOrDefault();
            if (documentation is not null) yield return documentation;
        }
    }

    private static IEnumerable<string> FindReferencePackDocumentation(string assemblyName)
    {
        var runtimeDirectory = RuntimeEnvironment.GetRuntimeDirectory();
        var dotnetRoot = Directory.GetParent(runtimeDirectory)?.Parent?.Parent?.FullName;
        if (dotnetRoot is null) yield break;

        var packs = Path.Combine(dotnetRoot, "packs", "Microsoft.NETCore.App.Ref");
        if (!Directory.Exists(packs)) yield break;
        foreach (var version in Directory.EnumerateDirectories(packs)
            .OrderByDescending(path => ParseVersion(Path.GetFileName(path)))
            .Take(1))
        {
            var documentation = Directory.EnumerateFiles(
                    Path.Combine(version, "ref"),
                    $"{assemblyName}.xml",
                    SearchOption.AllDirectories)
                .FirstOrDefault();
            if (documentation is not null) yield return documentation;
        }
    }

    private static string? GetMemberId(MemberInfo member) => member switch
    {
        MethodInfo method => GetMethodId(method),
        PropertyInfo property => $"P:{GetTypeName(property.DeclaringType!)}.{property.Name}",
        _ => null,
    };

    private static string GetMethodId(MethodInfo method)
    {
        var parameters = method.GetParameters();
        var parameterList = parameters.Length == 0
            ? string.Empty
            : $"({string.Join(",", parameters.Select(parameter => GetParameterTypeName(parameter.ParameterType)))})";
        var genericArity = method.IsGenericMethod ? $"``{method.GetGenericArguments().Length}" : string.Empty;
        return $"M:{GetTypeName(method.DeclaringType!)}.{method.Name}{genericArity}{parameterList}";
    }

    private static string GetTypeName(Type type)
    {
        if (type.IsConstructedGenericType) type = type.GetGenericTypeDefinition();
        return (type.FullName ?? type.Name).Replace('+', '.');
    }

    private static string GetParameterTypeName(Type type)
    {
        if (type.IsByRef) return $"{GetParameterTypeName(type.GetElementType()!)}@";
        if (type.IsPointer) return $"{GetParameterTypeName(type.GetElementType()!)}*";
        if (type.IsGenericParameter) return $"{(type.DeclaringMethod is null ? "!" : "!!")}{type.GenericParameterPosition}";
        if (type.IsArray) return $"{GetParameterTypeName(type.GetElementType()!)}[]";
        if (!type.IsGenericType) return GetTypeName(type);

        var definition = type.GetGenericTypeDefinition();
        var name = GetTypeName(definition);
        var tick = name.IndexOf('`');
        if (tick >= 0) name = name[..tick];
        return $"{name}{{{string.Join(",", type.GetGenericArguments().Select(GetParameterTypeName))}}}";
    }

    private static string Render(IEnumerable<XNode> nodes) => string.Concat(nodes.Select(Render));

    private static string Render(XNode node) => node switch
    {
        XText text => text.Value,
        XElement element when element.Name.LocalName == "see" =>
            element.Attribute("langword")?.Value ?? GetReferenceLabel(element.Attribute("cref")?.Value),
        XElement element when element.Name.LocalName == "paramref" => element.Attribute("name")?.Value ?? string.Empty,
        XElement element when element.Name.LocalName == "c" => $"`{NormalizeWhitespace(element.Value)}`",
        XElement element => Render(element.Nodes()),
        _ => string.Empty,
    };

    private static string GetReferenceLabel(string? reference)
    {
        if (string.IsNullOrEmpty(reference)) return string.Empty;
        var separator = Math.Max(reference.LastIndexOf('.'), reference.LastIndexOf(':'));
        var label = separator >= 0 ? reference[(separator + 1)..] : reference;
        var parameters = label.IndexOf('(');
        return parameters >= 0 ? label[..parameters] : label;
    }

    private static string NormalizeWhitespace(string value) =>
        string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static bool IsFrameworkDirectory(string? name) =>
        name is not null && (name.StartsWith("net", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("portable", StringComparison.OrdinalIgnoreCase));

    private static Version ParseVersion(string value) =>
        Version.TryParse(value.Split('-')[0], out var version) ? version : new Version();

    private static Version ParseFrameworkVersion(string? value)
    {
        if (value is null || !value.StartsWith("net", StringComparison.OrdinalIgnoreCase)) return new Version();
        var digits = new string(value.Skip(3).TakeWhile(character => char.IsDigit(character) || character == '.').ToArray());
        if (digits.Length == 1) digits = $"{digits}.0";
        return Version.TryParse(digits, out var version) ? version : new Version();
    }
}
