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
                var exists = session.VisibleVariables().ContainsKey(name);
                session.RemoveVariable("$" + name);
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
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        providers.NewDrive("Pwr", "FileSystem", root, "Current filesystem", home, isDefault: true);
        if (OperatingSystem.IsWindows())
        {
            foreach (var systemDrive in DriveInfo.GetDrives().Where(drive => drive.IsReady))
                providers.NewDrive(systemDrive.Name.TrimEnd('\\', ':'), "FileSystem", systemDrive.Name,
                    "Filesystem", home, isDefault: true);
        }
        providers.NewDrive("Temp", "FileSystem", Path.GetTempPath(), "Temporary files", isDefault: true);
        providers.NewDrive("Env", "Environment", "", "Process environment", isDefault: true);
        providers.NewDrive("Variable", "Variable", "", "Session variables", isDefault: true);
        providers.NewDrive("Function", "Function", "", "Session functions", isDefault: true);
        providers.NewDrive("Alias", "Alias", "", "Session aliases", isDefault: true);
        if (OperatingSystem.IsWindows())
        {
            providers.NewDrive("HKLM", "Registry", "HKEY_LOCAL_MACHINE", "Local machine registry", isDefault: true);
            providers.NewDrive("HKCU", "Registry", "HKEY_CURRENT_USER", "Current user registry", isDefault: true);
            providers.NewDrive("Cert", "Certificate", "", "Certificate stores", isDefault: true);
        }
        providers.SetLocation("FileSystem::" + current, literal: true);
    }
}

internal sealed class FileSystemProvider : IPowerShellProvider, IItemProvider, IContainerProvider,
    INavigationProvider, IContentProvider, IPropertyProvider, ISecurityProvider, IFilterProvider,
    IDriveLifecycleProvider, IDynamicParameterProvider, IContainerCreationProvider
{
    public string Name => "FileSystem";
    public string Description => "Files and directories";
    public StringComparer PathComparer => OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public string NormalizePath(ProviderDrive drive, string path, string currentPath, bool allowNonexistent)
    {
        var root = Path.GetFullPath(drive.Root);
        var candidate = string.IsNullOrEmpty(path) ? root : path;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var isProviderPath = candidate.Equals(root, comparison) ||
            candidate.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, comparison);
        if (candidate.Length > 0 && (candidate[0] == '/' || candidate[0] == '\\') &&
            !isProviderPath &&
            !candidate.StartsWith("//", StringComparison.Ordinal) &&
            !candidate.StartsWith("\\\\", StringComparison.Ordinal))
            candidate = Path.Combine(root, candidate.TrimStart('/', '\\'));
        if (!Path.IsPathRooted(candidate)) candidate = Path.Combine(
            string.IsNullOrEmpty(currentPath) ? root : currentPath, candidate);
        candidate = Path.GetFullPath(candidate);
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
    public string? GetHomePath(ProviderDrive drive) => drive.Home ??
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public IEnumerable<string> ExpandPath(ProviderDrive drive, string path,
        CancellationToken cancellationToken = default)
    {
        var root = Path.GetPathRoot(path)!;
        var parts = path[root.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);
        foreach (var match in Expand(root, 0)) yield return match;

        IEnumerable<string> Expand(string parent, int index)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (index == parts.Length)
            {
                yield return NormalizePath(drive, parent, "", false);
                yield break;
            }
            if (!ProviderWildcard.ContainsPattern(parts[index]))
            {
                var child = Path.Combine(parent, ProviderWildcard.Unescape(parts[index]));
                if (!Directory.Exists(child) && !File.Exists(child)) yield break;
                foreach (var match in Expand(child, index + 1)) yield return match;
                yield break;
            }
            if (!Directory.Exists(parent)) yield break;
            _ = NormalizePath(drive, parent, "", false);
            var matches = ProviderWildcard.Compile(parts[index], OperatingSystem.IsWindows(), fileSystem: true);
            foreach (var info in new DirectoryInfo(parent).EnumerateFileSystemInfos())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!matches(info.Name)) continue;
                // The parent is checked once; link targets add a new physical boundary.
                if (info.LinkTarget is not null) _ = NormalizePath(drive, info.FullName, "", false);
                if (index + 1 == parts.Length) yield return info.FullName;
                else foreach (var match in Expand(info.FullName, index + 1)) yield return match;
            }
        }
    }

    public ProviderItem GetItem(ResolvedProviderPath path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Validate(path);
        var directory = Directory.Exists(path.ProviderPath);
        if (!directory && !File.Exists(path.ProviderPath)) throw NotFound(path.ProviderPath);
        var info = directory ? (FileSystemInfo)new DirectoryInfo(path.ProviderPath) : new FileInfo(path.ProviderPath);
        return Item(path, info);
    }

    public ProviderItem CreateItem(ResolvedProviderPath path, object? value, bool force,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Validate(path);
        if (!force && (File.Exists(path.ProviderPath) || Directory.Exists(path.ProviderPath)))
            throw ProviderSession.Error("ItemAlreadyExists", ProviderErrorCategory.ItemAlreadyExists,
                $"Path '{path.ProviderPath}' already exists.", path.ProviderPath);
        if (force) Directory.CreateDirectory(Path.GetDirectoryName(path.ProviderPath)!);
        using (var stream = new FileStream(path.ProviderPath, force ? FileMode.Create : FileMode.CreateNew, FileAccess.Write))
        using (var writer = new StreamWriter(stream))
            writer.Write(Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture));
        return GetItem(path, cancellationToken);
    }

    public void RemoveItem(ResolvedProviderPath path, bool recurse, bool force,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Validate(path);
        if (force && (File.Exists(path.ProviderPath) || Directory.Exists(path.ProviderPath)))
            File.SetAttributes(path.ProviderPath, File.GetAttributes(path.ProviderPath) & ~FileAttributes.ReadOnly);
        if (Directory.Exists(path.ProviderPath)) Directory.Delete(path.ProviderPath, recurse);
        else if (File.Exists(path.ProviderPath)) File.Delete(path.ProviderPath);
        else throw NotFound(path.ProviderPath);
    }

    public ProviderItem CreateContainer(ResolvedProviderPath path, bool force,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Validate(path);
        if (File.Exists(path.ProviderPath) || !force && Directory.Exists(path.ProviderPath))
            throw ProviderSession.Error("ItemAlreadyExists", ProviderErrorCategory.ItemAlreadyExists,
                $"Path '{path.ProviderPath}' already exists.", path.ProviderPath);
        Directory.CreateDirectory(path.ProviderPath);
        return GetItem(path, cancellationToken);
    }

    public bool IsContainer(ResolvedProviderPath path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Validate(path);
        return Directory.Exists(path.ProviderPath);
    }

    public IEnumerable<ProviderItem> GetChildren(ResolvedProviderPath path, bool recurse, string? filter,
        bool force = false, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Validate(path);
        if (!Directory.Exists(path.ProviderPath)) throw NotFound(path.ProviderPath);
        var matches = filter is null ? null : ProviderWildcard.Compile(filter, OperatingSystem.IsWindows(), fileSystem: true);
        foreach (var info in new DirectoryInfo(path.ProviderPath).EnumerateFileSystemInfos())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var resolved = path with { ProviderPath = info.FullName, DisplayPath = info.FullName };
            // The directory was validated above. Only links introduce a new physical boundary.
            if (info.LinkTarget is not null) Validate(resolved);
            if (!force && (info.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
            var item = Item(resolved, info);
            if (matches is null || matches(item.Name)) yield return item;
            // Default recursion never follows directory links, including cycles.
            if (recurse && item.IsContainer && item.Value is DirectoryInfo { LinkTarget: null })
                foreach (var nested in GetChildren(resolved, true, filter, force, cancellationToken)) yield return nested;
        }
    }

    public IEnumerable<object?> ReadContent(ResolvedProviderPath path,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Validate(path);
        foreach (var line in File.ReadLines(path.ProviderPath))
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return line;
        }
    }

    public void WriteContent(ResolvedProviderPath path, IEnumerable<object?> content, bool append,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Validate(path);
        using var writer = new StreamWriter(path.ProviderPath, append);
        foreach (var item in content)
        {
            cancellationToken.ThrowIfCancellationRequested();
            writer.WriteLine(Convert.ToString(item, System.Globalization.CultureInfo.InvariantCulture));
        }
    }

    public void ClearContent(ResolvedProviderPath path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Validate(path);
        using var stream = new FileStream(path.ProviderPath, FileMode.Truncate, FileAccess.Write);
    }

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
        Validate(path);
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
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Validate(path);
        if (OperatingSystem.IsWindows())
            return Directory.Exists(path.ProviderPath)
                ? System.IO.FileSystemAclExtensions.GetAccessControl(new DirectoryInfo(path.ProviderPath))
                : System.IO.FileSystemAclExtensions.GetAccessControl(new FileInfo(path.ProviderPath));
        return File.GetUnixFileMode(path.ProviderPath);
    }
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
        if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw ProviderSession.Error("PathOutsideDriveRoot", ProviderErrorCategory.AccessDenied,
                $"Path '{candidate}' escapes drive root '{root}'.", candidate);
    }

    private static void EnsurePhysicalPathInside(string root, string candidate)
    {
        var rootInfo = new DirectoryInfo(root);
        var physicalRoot = rootInfo.LinkTarget is null ? root : rootInfo.ResolveLinkTarget(true)?.FullName ?? root;
        var cursor = physicalRoot;
        var relative = Path.GetRelativePath(root, candidate);
        foreach (var part in relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                     StringSplitOptions.RemoveEmptyEntries))
        {
            cursor = Path.Combine(cursor, part);
            var info = Directory.Exists(cursor) ? (FileSystemInfo)new DirectoryInfo(cursor) : new FileInfo(cursor);
            if (!info.Exists || info.LinkTarget is null) continue;
            var target = info.ResolveLinkTarget(true)?.FullName;
            if (target is not null)
            {
                EnsureInside(physicalRoot, target);
                cursor = target;
            }
        }
    }

    private void Validate(ResolvedProviderPath path) =>
        _ = NormalizePath(path.Drive, path.ProviderPath, "", allowNonexistent: true);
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
        var matches = ProviderWildcard.Compile(path, ReferenceEquals(PathComparer, StringComparer.OrdinalIgnoreCase));
        foreach (var key in Snapshot().Keys)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (matches(key))
                yield return key;
        }
    }
    public ProviderItem GetItem(ResolvedProviderPath path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (path.ProviderPath.Length == 0) return Item(path, string.Empty, null, true);
        if (!Snapshot().TryGetValue(path.ProviderPath, out var value)) throw Missing(path.ProviderPath);
        return Item(path, path.ProviderPath, value, false);
    }
    public ProviderItem CreateItem(ResolvedProviderPath path, object? value, bool force,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!force && Snapshot().ContainsKey(path.ProviderPath))
            throw ProviderSession.Error("ItemAlreadyExists", ProviderErrorCategory.ItemAlreadyExists,
                $"{Name} item '{path.ProviderPath}' already exists.", path.ProviderPath);
        Set(path.ProviderPath, value);
        return GetItem(path, cancellationToken);
    }
    public void RemoveItem(ResolvedProviderPath path, bool recurse, bool force,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Remove(path.ProviderPath)) throw Missing(path.ProviderPath);
    }
    public bool IsContainer(ResolvedProviderPath path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return path.ProviderPath.Length == 0;
    }
    public IEnumerable<ProviderItem> GetChildren(ResolvedProviderPath path, bool recurse, string? filter,
        bool force = false, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (path.ProviderPath.Length != 0) throw ProviderSession.Error("PathNotContainer",
            ProviderErrorCategory.InvalidPath, $"{Name} item '{path.ProviderPath}' is not a container.", path.ProviderPath);
        var matches = filter is null ? null : ProviderWildcard.Compile(filter,
            ReferenceEquals(PathComparer, StringComparer.OrdinalIgnoreCase));
        foreach (var pair in Snapshot())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (matches is null || matches(pair.Key)) yield return Item(path, pair.Key, pair.Value, false);
        }
    }
    public IEnumerable<object?> ReadContent(ResolvedProviderPath path,
        CancellationToken cancellationToken = default)
    { yield return GetItem(path, cancellationToken).Value; }
    public void WriteContent(ResolvedProviderPath path, IEnumerable<object?> content, bool append,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        object? last = null;
        foreach (var value in content)
        {
            cancellationToken.ThrowIfCancellationRequested();
            last = value;
        }
        if (append && Snapshot().TryGetValue(path.ProviderPath, out var existing))
            last = Convert.ToString(existing, System.Globalization.CultureInfo.InvariantCulture) +
                Convert.ToString(last, System.Globalization.CultureInfo.InvariantCulture);
        cancellationToken.ThrowIfCancellationRequested();
        Set(path.ProviderPath, last);
    }
    public void ClearContent(ResolvedProviderPath path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _ = GetItem(path, cancellationToken);
        Set(path.ProviderPath, null);
    }
    public IReadOnlyDictionary<string, object?> GetProperties(ResolvedProviderPath path,
        CancellationToken cancellationToken = default) => GetItem(path, cancellationToken).Properties!;
    public void SetProperty(ResolvedProviderPath path, string name, object? value,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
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
    internal void EnsureSupported()
    {
        if (!supported) throw ProviderSession.Error($"{Name}ProviderUnsupportedPlatform",
            ProviderErrorCategory.NotSupported, $"The {Name} provider is not supported on this platform.", Name);
    }
    public string NormalizePath(ProviderDrive drive, string path, string currentPath, bool allowNonexistent)
    {
        EnsureSupported();
        return path.TrimStart('/', '\\');
    }
    public string GetParentPath(ProviderDrive drive, string path) => Path.GetDirectoryName(path) ?? string.Empty;
    public string GetChildName(ProviderDrive drive, string path) => Path.GetFileName(path);
    public string? GetHomePath(ProviderDrive drive) => null;
    public IEnumerable<string> ExpandPath(ProviderDrive drive, string path,
        CancellationToken cancellationToken = default) => [];
}
