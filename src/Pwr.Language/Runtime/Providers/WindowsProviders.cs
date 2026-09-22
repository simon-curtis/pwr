using System.Runtime.Versioning;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Win32;

namespace Pwr.Language.Runtime.Providers;

internal abstract class WindowsStoreProvider : IPowerShellProvider, IItemProvider,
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
        CancellationToken cancellationToken = default)
    {
        var parts = Split(path);
        foreach (var match in Expand(string.Empty, 0)) yield return match;

        IEnumerable<string> Expand(string parent, int index)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (index == parts.Length) { yield return parent; yield break; }
            var resolved = new ResolvedProviderPath(this, drive, parent, parent, path, true, false);
            var matches = ProviderWildcard.Compile(parts[index], ignoreCase: true);
            foreach (var child in ReadChildren(resolved, cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!matches(child.Name)) continue;
                foreach (var match in Expand(child.Path, index + 1)) yield return match;
            }
        }
    }
    public ProviderItem GetItem(ResolvedProviderPath path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ReadItem(path);
    }
    public virtual ProviderItem CreateItem(ResolvedProviderPath path, object? value, bool force,
        CancellationToken cancellationToken = default) => throw ReadOnly(path.ProviderPath);
    public virtual void RemoveItem(ResolvedProviderPath path, bool recurse, bool force,
        CancellationToken cancellationToken = default) => throw ReadOnly(path.ProviderPath);
    public bool IsContainer(ResolvedProviderPath path, CancellationToken cancellationToken = default) =>
        GetItem(path, cancellationToken).IsContainer;
    public IEnumerable<ProviderItem> GetChildren(ResolvedProviderPath path, bool recurse, string? filter,
        bool force = false, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var matches = filter is null ? null : ProviderWildcard.Compile(filter, ignoreCase: true);
        foreach (var child in ReadChildren(path, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (matches is null || matches(child.Name)) yield return child;
            if (recurse && child.IsContainer)
            {
                var nestedPath = path with { ProviderPath = child.Path };
                foreach (var nested in GetChildren(nestedPath, true, filter, force, cancellationToken)) yield return nested;
            }
        }
    }
    public IReadOnlyDictionary<string, object?> GetProperties(ResolvedProviderPath path,
        CancellationToken cancellationToken = default) => GetItem(path, cancellationToken).Properties!;
    public virtual void SetProperty(ResolvedProviderPath path, string name, object? value,
        CancellationToken cancellationToken = default) => throw ReadOnly(path.ProviderPath);

    protected ProviderException Missing(string path) => ProviderSession.Error("PathNotFound",
        ProviderErrorCategory.ItemNotFound, $"{Name} path '{path}' was not found.", path);
    private ProviderException ReadOnly(string path) => ProviderSession.Error("ProviderReadOnly",
        ProviderErrorCategory.NotSupported, $"Provider '{Name}' exposes this store as read-only.", path);
    private static string[] Split(string path) =>
        path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
}

[SupportedOSPlatform("windows")]
internal sealed class RegistryProvider : WindowsStoreProvider, IDynamicPropertyProvider
{
    public override string Name => "Registry";
    public override string Description => "Windows registry keys and values";

    public override ProviderItem CreateItem(ResolvedProviderPath path, object? value, bool force,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (path.ProviderPath.Length == 0) throw RootMutation(path);
        using var root = OpenRoot(path.Drive.Root);
        using (var existing = root.OpenSubKey(FullPath(path.Drive.Root, path.ProviderPath)))
        {
            if (existing is not null && !force)
                throw ProviderSession.Error("ItemAlreadyExists", ProviderErrorCategory.ItemAlreadyExists,
                    $"Registry key '{path.ProviderPath}' already exists.", path.ProviderPath);
        }
        var keyPath = FullPath(path.Drive.Root, path.ProviderPath);
        if (force) root.DeleteSubKeyTree(keyPath, throwOnMissingSubKey: false);
        using var key = root.CreateSubKey(keyPath);
        if (value is not null) key.SetValue(string.Empty, value);
        return Item(path, key, GetName(path.ProviderPath));
    }

    public override void RemoveItem(ResolvedProviderPath path, bool recurse, bool force,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (path.ProviderPath.Length == 0) throw RootMutation(path);
        using var root = OpenRoot(path.Drive.Root);
        var keyPath = FullPath(path.Drive.Root, path.ProviderPath);
        using (var existing = root.OpenSubKey(keyPath))
        {
            if (existing is null) throw Missing(path.ProviderPath);
            if (!recurse && existing.SubKeyCount > 0)
                throw ProviderSession.Error("RegistryKeyHasChildren", ProviderErrorCategory.InvalidOperation,
                    "Removing a key with children requires recursion.", path.ProviderPath);
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (recurse) root.DeleteSubKeyTree(keyPath);
        else root.DeleteSubKey(keyPath);
    }

    public override void SetProperty(ResolvedProviderPath path, string name, object? value,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var key = Open(path.Drive.Root, path.ProviderPath, writable: true) ?? throw Missing(path.ProviderPath);
        key.SetValue(name, value ?? string.Empty);
    }

    public void CreateProperty(ResolvedProviderPath path, string name, object? value,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var key = Open(path.Drive.Root, path.ProviderPath, writable: true) ?? throw Missing(path.ProviderPath);
        if (key.GetValueNames().Contains(name, StringComparer.OrdinalIgnoreCase))
            throw ProviderSession.Error("PropertyAlreadyExists", ProviderErrorCategory.ItemAlreadyExists,
                $"Registry value '{name}' already exists.", name);
        key.SetValue(name, value ?? string.Empty);
    }

    public void RemoveProperty(ResolvedProviderPath path, string name,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var key = Open(path.Drive.Root, path.ProviderPath, writable: true) ?? throw Missing(path.ProviderPath);
        if (!key.GetValueNames().Contains(name, StringComparer.OrdinalIgnoreCase)) throw Missing(name);
        key.DeleteValue(name);
    }

    private static ProviderException RootMutation(ResolvedProviderPath path) => ProviderSession.Error(
        "RegistryRootMutationNotSupported", ProviderErrorCategory.InvalidOperation,
        "The root of a registry drive cannot be created or removed.", path.OriginalPath);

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
        return new(name, path.ProviderPath, Name, path.Drive.Name, true, key.Name, properties);
    }

    private static RegistryKey? Open(string root, string path, bool writable = false)
    {
        using var hive = OpenRoot(root);
        return hive.OpenSubKey(FullPath(root, path), writable);
    }
    private static RegistryKey OpenRoot(string root)
    {
        var hiveName = root.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        var hive = hiveName?.ToUpperInvariant() switch
        {
            "HKEY_CURRENT_USER" or "HKCU" => RegistryHive.CurrentUser,
            "HKEY_LOCAL_MACHINE" or "HKLM" => RegistryHive.LocalMachine,
            "HKEY_CLASSES_ROOT" or "HKCR" => RegistryHive.ClassesRoot,
            "HKEY_USERS" or "HKU" => RegistryHive.Users,
            "HKEY_CURRENT_CONFIG" or "HKCC" => RegistryHive.CurrentConfig,
            _ => throw ProviderSession.Error("InvalidRegistryRoot", ProviderErrorCategory.InvalidPath,
                $"Unknown registry hive '{hiveName}'.", root),
        };
        return RegistryKey.OpenBaseKey(hive, RegistryView.Default);
    }
    private static string FullPath(string root, string path)
    {
        var separator = root.IndexOfAny(['/', '\\']);
        var prefix = separator < 0 ? string.Empty : root[(separator + 1)..].Trim('/', '\\').Replace('/', '\\');
        return Join(prefix, path);
    }
    private static string GetName(string path) => path.Length == 0 ? string.Empty : path[(path.LastIndexOf('\\') + 1)..];
    private static string Join(string parent, string child) => parent.Length == 0 ? child : parent + "\\" + child;
}

[SupportedOSPlatform("windows")]
internal sealed class CertificateProvider : WindowsStoreProvider
{
    public override string Name => "Certificate";
    public override string Description => "Windows certificate stores";

    protected override ProviderItem ReadItem(ResolvedProviderPath path)
    {
        var parts = Parts(path.ProviderPath);
        if (parts.Length == 0) return Item(path, string.Empty, true, null);
        if (!TryLocation(parts[0], out var location)) throw Missing(path.ProviderPath);
        if (parts.Length == 1) return Item(path, parts[0], true, location);
        if (parts.Length > 3) throw Missing(path.ProviderPath);
        using var store = OpenStore(parts[1], location);
        if (parts.Length == 2) return Item(path, parts[1], true, store.Name);
        var certificates = store.Certificates;
        try
        {
            var certificate = certificates.FirstOrDefault(candidate =>
                candidate.Thumbprint.Equals(parts[2], StringComparison.OrdinalIgnoreCase)) ?? throw Missing(path.ProviderPath);
            return Item(path, certificate.Thumbprint, false, Snapshot(certificate));
        }
        finally
        {
            foreach (var certificate in certificates) certificate.Dispose();
        }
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
            using var hive = RegistryKey.OpenBaseKey(location == StoreLocation.CurrentUser
                ? RegistryHive.CurrentUser : RegistryHive.LocalMachine, RegistryView.Default);
            using var stores = hive.OpenSubKey(@"Software\Microsoft\SystemCertificates");
            foreach (var name in stores?.GetSubKeyNames() ?? [])
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return Item(path with { ProviderPath = parts[0] + "\\" + name }, name, true, name);
            }
            yield break;
        }
        if (parts.Length != 2) yield break;
        using var store = OpenStore(parts[1], location);
        var certificates = store.Certificates;
        try
        {
            foreach (var certificate in certificates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return Item(path with { ProviderPath = path.ProviderPath + "\\" + certificate.Thumbprint },
                    certificate.Thumbprint, false, Snapshot(certificate));
            }
        }
        finally
        {
            foreach (var certificate in certificates) certificate.Dispose();
        }
    }

    private ProviderItem Item(ResolvedProviderPath path, string name, bool container, object? value) => new(
        name, path.ProviderPath, Name, path.Drive.Name, container, value,
        new Dictionary<string, object?>
        {
            ["Name"] = name,
            ["Subject"] = value is ProviderCertificateInfo certificate ? certificate.Subject : null,
            ["Thumbprint"] = value is ProviderCertificateInfo item ? item.Thumbprint : null,
            ["NotAfter"] = value is ProviderCertificateInfo dated ? dated.NotAfter : null,
        });
    private static ProviderCertificateInfo Snapshot(X509Certificate2 certificate) => new(
        certificate.Subject, certificate.Issuer, certificate.Thumbprint,
        certificate.NotBefore, certificate.NotAfter, certificate.HasPrivateKey);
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
        try
        {
            store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
            return store;
        }
        catch
        {
            store.Dispose();
            throw;
        }
    }
}
