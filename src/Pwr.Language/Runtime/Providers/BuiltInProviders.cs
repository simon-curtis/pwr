using System.IO.Enumeration;

namespace Pwr.Language.Runtime.Providers;

internal static class BuiltInProviderRegistration
{
    public static void Register(ProviderSession providers, EvaluationSession session)
    {
        providers.RegisterProvider(new FileSystemProvider());
        providers.RegisterProvider(new EnvironmentProvider());
        providers.RegisterProvider(new SessionStateProvider("Variable", session.VisibleVariables,
            (name, value) => session.SetVariableValue(name, value), name =>
            {
                var exists = session.GetVariableValue(name) is not null;
                session.RemoveVariable(name);
                return exists;
            }));
        providers.RegisterProvider(new SessionStateProvider("Function", session.VisibleFunctions,
            null, session.RemoveFunction));
        providers.RegisterProvider(new SessionStateProvider("Alias", session.VisibleAliases,
            (name, value) => session.SetAlias(name, Convert.ToString(value,
                System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty), session.RemoveAlias));
        providers.RegisterProvider(OperatingSystem.IsWindows()
            ? new RegistryProvider() : new PlatformProvider("Registry", false));
        providers.RegisterProvider(OperatingSystem.IsWindows()
            ? new CertificateProvider() : new PlatformProvider("Certificate", false));

        var current = Path.GetFullPath(Environment.CurrentDirectory);
        var root = Path.GetPathRoot(current) ?? current;
        providers.NewDrive("Pwr", "FileSystem", root, "Current filesystem", current, isDefault: true);
        providers.SetLocation("FileSystem::" + current, literal: true);
        providers.NewDrive("Env", "Environment", "", "Process environment", isDefault: true);
        providers.NewDrive("Variable", "Variable", "", "Session variables", isDefault: true);
        providers.NewDrive("Function", "Function", "", "Session functions", isDefault: true);
        providers.NewDrive("Alias", "Alias", "", "Session aliases", isDefault: true);
        if (OperatingSystem.IsWindows())
        {
            providers.NewDrive("HKLM", "Registry", "HKEY_LOCAL_MACHINE", "Local machine registry", isDefault: true);
            providers.NewDrive("Cert", "Certificate", "", "Certificate stores", isDefault: true);
        }
    }
}

internal sealed class FileSystemProvider : IPowerShellProvider, IItemProvider, IContainerProvider,
    INavigationProvider, IContentProvider, IPropertyProvider, ISecurityProvider, IFilterProvider,
    IDriveLifecycleProvider, IDynamicParameterProvider
{
    public string Name => "FileSystem";
    public string Description => "Files and directories";
    public StringComparer PathComparer => OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public string NormalizePath(ProviderDrive drive, string path, string currentPath, bool allowNonexistent)
    {
        var root = Path.GetFullPath(drive.Root);
        var candidate = string.IsNullOrEmpty(path) ? root : path;
        if (candidate.Length > 0 && (candidate[0] == '/' || candidate[0] == '\\') &&
            !candidate.StartsWith("//", StringComparison.Ordinal) &&
            !candidate.StartsWith("\\\\", StringComparison.Ordinal))
            candidate = Path.Combine(root, candidate.TrimStart('/', '\\'));
        if (!Path.IsPathRooted(candidate)) candidate = Path.Combine(
            string.IsNullOrEmpty(currentPath) ? root : currentPath, candidate);
        candidate = Path.GetFullPath(Unescape(candidate));
        EnsureInside(root, candidate);
        if (!allowNonexistent && !File.Exists(candidate) && !Directory.Exists(candidate))
            throw ProviderSession.Error("PathNotFound", ProviderErrorCategory.ItemNotFound,
                $"Path '{candidate}' was not found.", candidate);
        EnsurePhysicalPathInside(root, candidate);
        return candidate;
    }

    public string GetParentPath(ProviderDrive drive, string path) =>
        Directory.GetParent(path)?.FullName ?? Path.GetFullPath(drive.Root);
    public string GetChildName(ProviderDrive drive, string path) => Path.GetFileName(path);
    public string? GetHomePath(ProviderDrive drive) => drive.Home;

    public IEnumerable<string> ExpandPath(ProviderDrive drive, string path,
        CancellationToken cancellationToken = default)
    {
        var directory = Path.GetDirectoryName(path);
        var pattern = Path.GetFileName(path);
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory)) yield break;
        foreach (var item in Directory.EnumerateFileSystemEntries(directory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (FileSystemName.MatchesSimpleExpression(Unescape(pattern), Path.GetFileName(item),
                ignoreCase: OperatingSystem.IsWindows())) yield return Path.GetFullPath(item);
        }
    }

    public ProviderItem GetItem(ResolvedProviderPath path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var directory = Directory.Exists(path.ProviderPath);
        if (!directory && !File.Exists(path.ProviderPath)) throw NotFound(path.ProviderPath);
        var info = directory ? (FileSystemInfo)new DirectoryInfo(path.ProviderPath) : new FileInfo(path.ProviderPath);
        return Item(path, info);
    }

    public ProviderItem CreateItem(ResolvedProviderPath path, object? value, bool force,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!force && (File.Exists(path.ProviderPath) || Directory.Exists(path.ProviderPath)))
            throw ProviderSession.Error("ItemAlreadyExists", ProviderErrorCategory.ItemAlreadyExists,
                $"Path '{path.ProviderPath}' already exists.", path.ProviderPath);
        Directory.CreateDirectory(Path.GetDirectoryName(path.ProviderPath)!);
        File.WriteAllText(path.ProviderPath, Convert.ToString(value,
            System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty);
        return GetItem(path, cancellationToken);
    }

    public void RemoveItem(ResolvedProviderPath path, bool recurse, bool force,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Directory.Exists(path.ProviderPath)) Directory.Delete(path.ProviderPath, recurse);
        else if (File.Exists(path.ProviderPath)) File.Delete(path.ProviderPath);
        else throw NotFound(path.ProviderPath);
    }

    public bool IsContainer(ResolvedProviderPath path, CancellationToken cancellationToken = default) =>
        Directory.Exists(path.ProviderPath);

    public IEnumerable<ProviderItem> GetChildren(ResolvedProviderPath path, bool recurse, string? filter,
        CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(path.ProviderPath)) throw NotFound(path.ProviderPath);
        var option = recurse ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
        foreach (var child in Directory.EnumerateFileSystemEntries(path.ProviderPath, "*", option))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (filter is not null && !FileSystemName.MatchesSimpleExpression(filter, Path.GetFileName(child),
                    ignoreCase: OperatingSystem.IsWindows())) continue;
            var resolved = path with { ProviderPath = child, DisplayPath = child };
            yield return GetItem(resolved, cancellationToken);
        }
    }

    public IEnumerable<object?> ReadContent(ResolvedProviderPath path,
        CancellationToken cancellationToken = default)
    {
        foreach (var line in File.ReadLines(path.ProviderPath))
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return line;
        }
    }

    public void WriteContent(ResolvedProviderPath path, IEnumerable<object?> content, bool append,
        CancellationToken cancellationToken = default)
    {
        using var writer = new StreamWriter(path.ProviderPath, append);
        foreach (var item in content)
        {
            cancellationToken.ThrowIfCancellationRequested();
            writer.WriteLine(Convert.ToString(item, System.Globalization.CultureInfo.InvariantCulture));
        }
    }

    public void ClearContent(ResolvedProviderPath path, CancellationToken cancellationToken = default) =>
        File.WriteAllText(path.ProviderPath, string.Empty);

    public IReadOnlyDictionary<string, object?> GetProperties(ResolvedProviderPath path,
        CancellationToken cancellationToken = default)
    {
        var item = GetItem(path, cancellationToken);
        return item.Properties!;
    }

    public void SetProperty(ResolvedProviderPath path, string name, object? value,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var info = Directory.Exists(path.ProviderPath)
            ? (FileSystemInfo)new DirectoryInfo(path.ProviderPath) : new FileInfo(path.ProviderPath);
        if (name.Equals("Attributes", StringComparison.OrdinalIgnoreCase))
            info.Attributes = (FileAttributes)Convert.ToInt32(value,
                System.Globalization.CultureInfo.InvariantCulture);
        else if (name.Equals("LastWriteTimeUtc", StringComparison.OrdinalIgnoreCase))
            info.LastWriteTimeUtc = Convert.ToDateTime(value,
                System.Globalization.CultureInfo.InvariantCulture);
        else throw ProviderSession.Error("PropertyNotSupported", ProviderErrorCategory.NotSupported,
            $"Property '{name}' cannot be set.", name);
    }

    public object? GetSecurityDescriptor(ResolvedProviderPath path,
        CancellationToken cancellationToken = default) => OperatingSystem.IsWindows()
            ? File.GetAttributes(path.ProviderPath)
            : File.GetUnixFileMode(path.ProviderPath);
    public bool SupportsFilter(string operation) => operation.Equals("GetChildren", StringComparison.OrdinalIgnoreCase);
    public void Mount(ProviderDrive drive) => _ = NormalizePath(drive, "", "", false);
    public void Unmount(ProviderDrive drive) { }
    public IReadOnlyList<ProviderDynamicParameter> GetDynamicParameters(string operation,
        ResolvedProviderPath path) => operation.Equals("GetChildren", StringComparison.OrdinalIgnoreCase)
            ? [new("Filter", "string")] : [];

    private ProviderItem Item(ResolvedProviderPath path, FileSystemInfo info) => new(
        info.Name, info.FullName, Name, path.Drive.Name, info is DirectoryInfo, info,
        new Dictionary<string, object?>
        {
            ["Name"] = info.Name,
            ["FullName"] = info.FullName,
            ["Attributes"] = info.Attributes,
            ["LastWriteTimeUtc"] = info.LastWriteTimeUtc,
            ["Length"] = info is FileInfo file ? file.Length : null,
            ["LinkTarget"] = info.LinkTarget,
        });

    private static void EnsureInside(string root, string candidate)
    {
        var relative = Path.GetRelativePath(root, candidate);
        if (relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw ProviderSession.Error("PathOutsideDriveRoot", ProviderErrorCategory.AccessDenied,
                $"Path '{candidate}' escapes drive root '{root}'.", candidate);
    }

    private static void EnsurePhysicalPathInside(string root, string candidate)
    {
        var cursor = root;
        var relative = Path.GetRelativePath(root, candidate);
        foreach (var part in relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                     StringSplitOptions.RemoveEmptyEntries))
        {
            cursor = Path.Combine(cursor, part);
            var info = Directory.Exists(cursor) ? (FileSystemInfo)new DirectoryInfo(cursor) : new FileInfo(cursor);
            if (!info.Exists || info.LinkTarget is null) continue;
            var target = info.ResolveLinkTarget(true)?.FullName;
            if (target is not null) EnsureInside(root, target);
        }
    }

    private static string Unescape(string path) => path.Replace("`*", "*", StringComparison.Ordinal)
        .Replace("`?", "?", StringComparison.Ordinal).Replace("`[", "[", StringComparison.Ordinal);
    private static ProviderException NotFound(string path) => ProviderSession.Error(
        "PathNotFound", ProviderErrorCategory.ItemNotFound, $"Path '{path}' was not found.", path);
}

internal abstract class FlatProvider : IPowerShellProvider, IItemProvider, IContainerProvider,
    INavigationProvider, IContentProvider, IPropertyProvider
{
    public abstract string Name { get; }
    public abstract string Description { get; }
    public abstract StringComparer PathComparer { get; }
    protected abstract IReadOnlyDictionary<string, object?> Snapshot();
    protected abstract void Set(string name, object? value);
    protected abstract bool Remove(string name);

    public string NormalizePath(ProviderDrive drive, string path, string currentPath, bool allowNonexistent)
    {
        var normalized = path.Trim('/', '\\');
        if (normalized == ".") normalized = currentPath;
        if (normalized == "..") normalized = string.Empty;
        if (!allowNonexistent && normalized.Length > 0 && !Snapshot().ContainsKey(normalized)) throw Missing(normalized);
        return normalized;
    }
    public string GetParentPath(ProviderDrive drive, string path) => string.Empty;
    public string GetChildName(ProviderDrive drive, string path) => path;
    public string? GetHomePath(ProviderDrive drive) => null;
    public IEnumerable<string> ExpandPath(ProviderDrive drive, string path,
        CancellationToken cancellationToken = default)
    {
        foreach (var key in Snapshot().Keys)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (FileSystemName.MatchesSimpleExpression(path, key, ReferenceEquals(PathComparer, StringComparer.OrdinalIgnoreCase)))
                yield return key;
        }
    }
    public ProviderItem GetItem(ResolvedProviderPath path, CancellationToken cancellationToken = default)
    {
        if (path.ProviderPath.Length == 0) return Item(path, string.Empty, null, true);
        if (!Snapshot().TryGetValue(path.ProviderPath, out var value)) throw Missing(path.ProviderPath);
        return Item(path, path.ProviderPath, value, false);
    }
    public ProviderItem CreateItem(ResolvedProviderPath path, object? value, bool force,
        CancellationToken cancellationToken = default)
    { Set(path.ProviderPath, value); return GetItem(path, cancellationToken); }
    public void RemoveItem(ResolvedProviderPath path, bool recurse, bool force,
        CancellationToken cancellationToken = default)
    { if (!Remove(path.ProviderPath)) throw Missing(path.ProviderPath); }
    public bool IsContainer(ResolvedProviderPath path, CancellationToken cancellationToken = default) => path.ProviderPath.Length == 0;
    public IEnumerable<ProviderItem> GetChildren(ResolvedProviderPath path, bool recurse, string? filter,
        CancellationToken cancellationToken = default)
    {
        foreach (var pair in Snapshot())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (filter is null || FileSystemName.MatchesSimpleExpression(filter, pair.Key,
                    ReferenceEquals(PathComparer, StringComparer.OrdinalIgnoreCase))) yield return Item(path, pair.Key, pair.Value, false);
        }
    }
    public IEnumerable<object?> ReadContent(ResolvedProviderPath path,
        CancellationToken cancellationToken = default)
    { yield return GetItem(path, cancellationToken).Value; }
    public void WriteContent(ResolvedProviderPath path, IEnumerable<object?> content, bool append,
        CancellationToken cancellationToken = default) => Set(path.ProviderPath, content.LastOrDefault());
    public void ClearContent(ResolvedProviderPath path, CancellationToken cancellationToken = default) => Set(path.ProviderPath, null);
    public IReadOnlyDictionary<string, object?> GetProperties(ResolvedProviderPath path,
        CancellationToken cancellationToken = default) => GetItem(path, cancellationToken).Properties!;
    public void SetProperty(ResolvedProviderPath path, string name, object? value,
        CancellationToken cancellationToken = default)
    {
        if (!name.Equals("Value", StringComparison.OrdinalIgnoreCase)) throw ProviderSession.Error(
            "PropertyNotSupported", ProviderErrorCategory.NotSupported, $"Property '{name}' cannot be set.", name);
        Set(path.ProviderPath, value);
    }
    private ProviderItem Item(ResolvedProviderPath path, string name, object? value, bool container) => new(
        name, name, Name, path.Drive.Name, container, value,
        new Dictionary<string, object?> { ["Name"] = name, ["Value"] = value });
    private ProviderException Missing(string path) => ProviderSession.Error(
        "PathNotFound", ProviderErrorCategory.ItemNotFound, $"{Name} item '{path}' was not found.", path);
}

internal sealed class EnvironmentProvider : FlatProvider
{
    public override string Name => "Environment";
    public override string Description => "Process environment variables";
    public override StringComparer PathComparer => OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    protected override IReadOnlyDictionary<string, object?> Snapshot() => Environment.GetEnvironmentVariables()
        .Cast<System.Collections.DictionaryEntry>().ToDictionary(entry => (string)entry.Key,
            entry => entry.Value, PathComparer);
    protected override void Set(string name, object? value) =>
        Environment.SetEnvironmentVariable(name, Convert.ToString(value,
            System.Globalization.CultureInfo.InvariantCulture));
    protected override bool Remove(string name)
    {
        if (!Snapshot().ContainsKey(name)) return false;
        Environment.SetEnvironmentVariable(name, null); return true;
    }
}

internal sealed class SessionStateProvider(string name, Func<IReadOnlyDictionary<string, object?>> snapshot,
    Action<string, object?>? set, Func<string, bool> remove) : FlatProvider
{
    public override string Name { get; } = name;
    public override string Description => $"Live {Name.ToLowerInvariant()} session state";
    public override StringComparer PathComparer => StringComparer.OrdinalIgnoreCase;
    protected override IReadOnlyDictionary<string, object?> Snapshot() => snapshot();
    protected override void Set(string itemName, object? value)
    {
        if (set is null) throw ProviderSession.Error("ProviderReadOnly", ProviderErrorCategory.NotSupported,
            $"Provider '{Name}' does not support creating items.", itemName);
        set(itemName, value);
    }
    protected override bool Remove(string itemName) => remove(itemName);
}

internal sealed class PlatformProvider(string name, bool supported) : IPowerShellProvider, INavigationProvider
{
    public string Name { get; } = name;
    public string Description => supported ? $"Platform {Name.ToLowerInvariant()} store" : $"{Name} is unavailable on this platform";
    public StringComparer PathComparer => StringComparer.OrdinalIgnoreCase;
    public string NormalizePath(ProviderDrive drive, string path, string currentPath, bool allowNonexistent)
    {
        if (!supported) throw ProviderSession.Error($"{Name}ProviderUnsupportedPlatform",
            ProviderErrorCategory.NotSupported, $"The {Name} provider is not supported on this platform.", path);
        return path.TrimStart('/', '\\');
    }
    public string GetParentPath(ProviderDrive drive, string path) => Path.GetDirectoryName(path) ?? string.Empty;
    public string GetChildName(ProviderDrive drive, string path) => Path.GetFileName(path);
    public string? GetHomePath(ProviderDrive drive) => null;
    public IEnumerable<string> ExpandPath(ProviderDrive drive, string path,
        CancellationToken cancellationToken = default) => [];
}
