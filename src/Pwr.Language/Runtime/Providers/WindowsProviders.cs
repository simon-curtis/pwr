using System.Runtime.Versioning;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Win32;

namespace Pwr.Language.Runtime.Providers;

internal abstract class WindowsReadOnlyProvider : IPowerShellProvider, IItemProvider,
    IContainerProvider, INavigationProvider, IPropertyProvider
{
    public abstract string Name { get; }
    public abstract string Description { get; }
    public StringComparer PathComparer => StringComparer.OrdinalIgnoreCase;
    protected abstract ProviderItem ReadItem(ResolvedProviderPath path);
    protected abstract IEnumerable<ProviderItem> ReadChildren(ResolvedProviderPath path,
        CancellationToken cancellationToken);

    public string NormalizePath(ProviderDrive drive, string path, string currentPath, bool allowNonexistent)
    {
        var components = new List<string>();
        if (!path.StartsWith('/') && !path.StartsWith('\\') && currentPath.Length > 0)
            components.AddRange(Split(currentPath));
        foreach (var component in Split(path))
        {
            if (component == ".") continue;
            if (component == "..")
            {
                if (components.Count > 0) components.RemoveAt(components.Count - 1);
                continue;
            }
            components.Add(component);
        }
        return string.Join('\\', components);
    }

    public string GetParentPath(ProviderDrive drive, string path)
    {
        var separator = path.LastIndexOf('\\');
        return separator < 0 ? string.Empty : path[..separator];
    }
    public string GetChildName(ProviderDrive drive, string path) => Split(path).LastOrDefault() ?? string.Empty;
    public string? GetHomePath(ProviderDrive drive) => null;
    public IEnumerable<string> ExpandPath(ProviderDrive drive, string path,
        CancellationToken cancellationToken = default) => [];
    public ProviderItem GetItem(ResolvedProviderPath path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ReadItem(path);
    }
    public ProviderItem CreateItem(ResolvedProviderPath path, object? value, bool force,
        CancellationToken cancellationToken = default) => throw ReadOnly(path.ProviderPath);
    public void RemoveItem(ResolvedProviderPath path, bool recurse, bool force,
        CancellationToken cancellationToken = default) => throw ReadOnly(path.ProviderPath);
    public bool IsContainer(ResolvedProviderPath path, CancellationToken cancellationToken = default) =>
        ReadItem(path).IsContainer;
    public IEnumerable<ProviderItem> GetChildren(ResolvedProviderPath path, bool recurse, string? filter,
        CancellationToken cancellationToken = default)
    {
        foreach (var child in ReadChildren(path, cancellationToken))
        {
            if (filter is null || System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(
                    filter, child.Name, ignoreCase: true)) yield return child;
            if (recurse && child.IsContainer)
            {
                var nestedPath = path with { ProviderPath = child.Path };
                foreach (var nested in GetChildren(nestedPath, true, filter, cancellationToken)) yield return nested;
            }
        }
    }
    public IReadOnlyDictionary<string, object?> GetProperties(ResolvedProviderPath path,
        CancellationToken cancellationToken = default) => ReadItem(path).Properties!;
    public void SetProperty(ResolvedProviderPath path, string name, object? value,
        CancellationToken cancellationToken = default) => throw ReadOnly(path.ProviderPath);

    protected ProviderException Missing(string path) => ProviderSession.Error("PathNotFound",
        ProviderErrorCategory.ItemNotFound, $"{Name} path '{path}' was not found.", path);
    private ProviderException ReadOnly(string path) => ProviderSession.Error("ProviderReadOnly",
        ProviderErrorCategory.NotSupported, $"Provider '{Name}' exposes this store as read-only.", path);
    private static string[] Split(string path) =>
        path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
}

[SupportedOSPlatform("windows")]
internal sealed class RegistryProvider : WindowsReadOnlyProvider
{
    public override string Name => "Registry";
    public override string Description => "Windows registry keys and values";

    protected override ProviderItem ReadItem(ResolvedProviderPath path)
    {
        using var key = Open(path.Drive.Root, path.ProviderPath);
        if (key is null) throw Missing(path.ProviderPath);
        return Item(path, key, GetName(path.ProviderPath));
    }

    protected override IEnumerable<ProviderItem> ReadChildren(ResolvedProviderPath path,
        CancellationToken cancellationToken)
    {
        using var key = Open(path.Drive.Root, path.ProviderPath);
        if (key is null) throw Missing(path.ProviderPath);
        foreach (var name in key.GetSubKeyNames())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var childPath = Join(path.ProviderPath, name);
            using var child = key.OpenSubKey(name);
            if (child is not null) yield return Item(path with { ProviderPath = childPath }, child, name);
        }
    }

    private ProviderItem Item(ResolvedProviderPath path, RegistryKey key, string name)
    {
        var properties = key.GetValueNames().ToDictionary(valueName => valueName,
            valueName => key.GetValue(valueName), StringComparer.OrdinalIgnoreCase);
        properties["SubKeyCount"] = key.SubKeyCount;
        properties["ValueCount"] = key.ValueCount;
        return new(name, path.ProviderPath, Name, path.Drive.Name, true, key.Name, properties);
    }

    private static RegistryKey? Open(string root, string path)
    {
        var hive = root.Equals("HKEY_CURRENT_USER", StringComparison.OrdinalIgnoreCase)
            ? Registry.CurrentUser : Registry.LocalMachine;
        return path.Length == 0 ? hive : hive.OpenSubKey(path);
    }
    private static string GetName(string path) => path.Length == 0 ? string.Empty : path[(path.LastIndexOf('\\') + 1)..];
    private static string Join(string parent, string child) => parent.Length == 0 ? child : parent + "\\" + child;
}

[SupportedOSPlatform("windows")]
internal sealed class CertificateProvider : WindowsReadOnlyProvider
{
    public override string Name => "Certificate";
    public override string Description => "Windows certificate stores";

    protected override ProviderItem ReadItem(ResolvedProviderPath path)
    {
        var parts = Parts(path.ProviderPath);
        if (parts.Length == 0) return Item(path, string.Empty, true, null);
        if (!TryLocation(parts[0], out var location)) throw Missing(path.ProviderPath);
        if (parts.Length == 1) return Item(path, parts[0], true, location);
        using var store = OpenStore(parts[1], location);
        if (parts.Length == 2) return Item(path, parts[1], true, store.Name);
        var certificate = store.Certificates.Find(X509FindType.FindByThumbprint, parts[2], validOnly: false)
            .OfType<X509Certificate2>().FirstOrDefault() ?? throw Missing(path.ProviderPath);
        return Item(path, certificate.Thumbprint, false, certificate);
    }

    protected override IEnumerable<ProviderItem> ReadChildren(ResolvedProviderPath path,
        CancellationToken cancellationToken)
    {
        var parts = Parts(path.ProviderPath);
        if (parts.Length == 0)
        {
            yield return Item(path with { ProviderPath = "CurrentUser" }, "CurrentUser", true, StoreLocation.CurrentUser);
            yield return Item(path with { ProviderPath = "LocalMachine" }, "LocalMachine", true, StoreLocation.LocalMachine);
            yield break;
        }
        if (!TryLocation(parts[0], out var location)) throw Missing(path.ProviderPath);
        if (parts.Length == 1)
        {
            foreach (var name in Enum.GetNames<StoreName>())
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return Item(path with { ProviderPath = parts[0] + "\\" + name }, name, true, name);
            }
            yield break;
        }
        if (parts.Length != 2) yield break;
        using var store = OpenStore(parts[1], location);
        foreach (var certificate in store.Certificates.OfType<X509Certificate2>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return Item(path with { ProviderPath = path.ProviderPath + "\\" + certificate.Thumbprint },
                certificate.Thumbprint, false, certificate);
        }
    }

    private ProviderItem Item(ResolvedProviderPath path, string name, bool container, object? value) => new(
        name, path.ProviderPath, Name, path.Drive.Name, container, value,
        new Dictionary<string, object?>
        {
            ["Name"] = name,
            ["Subject"] = value is X509Certificate2 certificate ? certificate.Subject : null,
            ["Thumbprint"] = value is X509Certificate2 item ? item.Thumbprint : null,
            ["NotAfter"] = value is X509Certificate2 dated ? dated.NotAfter : null,
        });
    private static string[] Parts(string path) => path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
    private static bool TryLocation(string name, out StoreLocation location)
    {
        if (name.Equals("CurrentUser", StringComparison.OrdinalIgnoreCase)) { location = StoreLocation.CurrentUser; return true; }
        if (name.Equals("LocalMachine", StringComparison.OrdinalIgnoreCase)) { location = StoreLocation.LocalMachine; return true; }
        location = default; return false;
    }
    private static X509Store OpenStore(string name, StoreLocation location)
    {
        var store = new X509Store(name, location);
        store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
        return store;
    }
}
