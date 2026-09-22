using System.Collections.Concurrent;

namespace Pwr.Language.Runtime.Providers;

/// <summary>
/// Session-owned provider registry, drive table, path resolver, and current-location state.
/// </summary>
public sealed class ProviderSession
{
    private readonly ConcurrentDictionary<string, IPowerShellProvider> _providers =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, ProviderDrive> _drives =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string> _locations =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly object _locationGate = new();
    private string _currentDrive = string.Empty;
    private string? _lastFileSystemLocation;

    internal ProviderSession(EvaluationSession session)
    {
        BuiltInProviderRegistration.Register(this, session);
    }

    /// <summary>Registers a provider implementation for this session.</summary>
    public void RegisterProvider(IPowerShellProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(provider.Name);
        if (!_providers.TryAdd(provider.Name, provider))
            throw Error("ProviderAlreadyExists", ProviderErrorCategory.ItemAlreadyExists,
                $"Provider '{provider.Name}' is already registered.", provider.Name);
    }

    /// <summary>Returns registered providers in deterministic name order.</summary>
    public IReadOnlyList<IPowerShellProvider> GetProviders() =>
        _providers.Values.OrderBy(provider => provider.Name, StringComparer.OrdinalIgnoreCase).ToArray();

    /// <summary>Returns session drives in deterministic name order.</summary>
    public IReadOnlyList<ProviderDrive> GetDrives() =>
        _drives.Values.OrderBy(drive => drive.Name, StringComparer.OrdinalIgnoreCase).ToArray();

    /// <summary>Creates a session-local drive and initializes its current location.</summary>
    public ProviderDrive NewDrive(
        string name,
        string providerName,
        string root,
        string description = "",
        string? home = null,
        bool isDefault = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(providerName);
        if (name.Contains(':') || name.Contains('/') || name.Contains('\\'))
            throw Error("InvalidDriveName", ProviderErrorCategory.InvalidPath,
                $"Drive name '{name}' is invalid.", name);
        var provider = GetProvider(providerName);
        var drive = new ProviderDrive(name, provider.Name, root, description, home, isDefault);
        if (!_drives.TryAdd(name, drive))
            throw Error("DriveAlreadyExists", ProviderErrorCategory.ItemAlreadyExists,
                $"Drive '{name}' already exists.", name);
        try
        {
            if (provider is IDriveLifecycleProvider lifecycle) lifecycle.Mount(drive);
            var navigation = Require<INavigationProvider>(provider, "Navigation");
            var initial = navigation.NormalizePath(drive, string.Empty, string.Empty, allowNonexistent: false);
            _locations[name] = initial;
            lock (_locationGate)
            {
                if (_currentDrive.Length == 0) _currentDrive = name;
            }
            return drive;
        }
        catch
        {
            _drives.TryRemove(name, out _);
            _locations.TryRemove(name, out _);
            throw;
        }
    }

    /// <summary>Removes a non-current session drive.</summary>
    public bool RemoveDrive(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        lock (_locationGate)
        {
            if (_currentDrive.Equals(name, StringComparison.OrdinalIgnoreCase))
                throw Error("DriveInUse", ProviderErrorCategory.InvalidOperation,
                    $"Drive '{name}' is the current drive and cannot be removed.", name);
            if (!_drives.TryRemove(name, out var drive)) return false;
            _locations.TryRemove(name, out _);
            if (GetProvider(drive.ProviderName) is IDriveLifecycleProvider lifecycle)
                lifecycle.Unmount(drive);
            return true;
        }
    }

    /// <summary>Resolves one path without expanding wildcard characters.</summary>
    public ResolvedProviderPath ResolvePath(
        string path,
        bool literal = false,
        bool allowNonexistent = false)
    {
        ArgumentNullException.ThrowIfNull(path);
        var original = path;
        var providerSeparator = path.IndexOf("::", StringComparison.Ordinal);
        IPowerShellProvider provider;
        ProviderDrive drive;
        if (providerSeparator > 0)
        {
            provider = GetProvider(path[..providerSeparator]);
            path = path[(providerSeparator + 2)..];
            drive = provider.Name.Equals("FileSystem", StringComparison.OrdinalIgnoreCase) && Path.IsPathFullyQualified(path)
                ? GetFileSystemDrive(path) : GetDefaultDrive(provider.Name);
            if (provider.Name.Equals("Registry", StringComparison.OrdinalIgnoreCase))
            {
                var separator = path.IndexOfAny(['/', '\\']);
                var root = separator < 0 ? path : path[..separator];
                var registryDrive = _drives.Values.FirstOrDefault(candidate =>
                    candidate.ProviderName.Equals("Registry", StringComparison.OrdinalIgnoreCase) &&
                    candidate.Root.Equals(root, StringComparison.OrdinalIgnoreCase));
                if (registryDrive is not null)
                {
                    drive = registryDrive;
                    path = separator < 0 ? "\\" : path[separator..];
                }
            }
        }
        else
        {
            var driveSeparator = FindDriveSeparator(path);
            if (driveSeparator > 0)
            {
                drive = GetDrive(path[..driveSeparator]);
                provider = GetProvider(drive.ProviderName);
                path = path[(driveSeparator + 1)..];
            }
            else if (path.StartsWith("\\\\", StringComparison.Ordinal))
            {
                drive = GetFileSystemDrive(path);
                provider = GetProvider(drive.ProviderName);
            }
            else
            {
                drive = GetCurrentDrive();
                provider = GetProvider(drive.ProviderName);
            }
        }
        var navigation = Require<INavigationProvider>(provider, "Navigation");
        var current = _locations.GetValueOrDefault(drive.Name) ?? string.Empty;
        if (path == "~" || path.StartsWith("~/", StringComparison.Ordinal) ||
            path.StartsWith("~\\", StringComparison.Ordinal))
        {
            var home = drive.Home ?? navigation.GetHomePath(drive) ??
                throw Error("HomeLocationNotSupported", ProviderErrorCategory.NotSupported,
                    $"Provider '{provider.Name}' does not define a home location.", original);
            path = path.Length == 1 ? home : CombineProviderPath(home, path[2..]);
            if (provider.Name.Equals("FileSystem", StringComparison.OrdinalIgnoreCase) && drive.IsDefault &&
                Path.IsPathFullyQualified(path)) drive = GetFileSystemDrive(path);
            current = string.Empty;
        }
        var hadWildcards = !literal && ProviderWildcard.ContainsPattern(path);
        if (!literal && !hadWildcards) path = ProviderWildcard.Unescape(path);
        var providerPath = Execute(() => navigation.NormalizePath(
            drive, path, current, allowNonexistent), original);
        return new ResolvedProviderPath(
            provider,
            drive,
            providerPath,
            FormatDisplayPath(drive, providerPath),
            original,
            hadWildcards,
            literal);
    }

    /// <summary>Resolves a path and expands provider-native wildcards unless literal.</summary>
    public IReadOnlyList<ResolvedProviderPath> ResolvePaths(
        string path,
        bool literal = false,
        bool allowNonexistent = false,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var resolved = ResolvePath(path, literal, allowNonexistent || !literal && ProviderWildcard.ContainsPattern(path));
        if (literal || !resolved.HadWildcards) return [resolved];
        var navigation = Require<INavigationProvider>(resolved.Provider, "Navigation");
        return Execute(() => navigation.ExpandPath(resolved.Drive, resolved.ProviderPath, cancellationToken)
            .Select(providerPath => resolved with
            {
                ProviderPath = providerPath,
                DisplayPath = FormatDisplayPath(resolved.Drive, providerPath),
            }).ToArray(), path);
    }

    /// <summary>Changes this session's location without changing the process directory.</summary>
    public ProviderLocation SetLocation(string path, bool literal = false)
    {
        var resolved = ResolvePaths(path, literal);
        if (resolved.Count != 1)
            throw Error("LocationPathMustResolveToSingleContainer", ProviderErrorCategory.InvalidPath,
                $"Location path '{path}' resolved to {resolved.Count} items.", path);
        var selected = resolved[0];
        var container = Require<IContainerProvider>(selected.Provider, "Container");
        if (!Execute(() => container.IsContainer(selected), path))
            throw Error("PathNotContainer", ProviderErrorCategory.InvalidPath,
                $"Path '{path}' is not a container.", path);
        lock (_locationGate)
        {
            _locations[selected.Drive.Name] = selected.ProviderPath;
            _currentDrive = selected.Drive.Name;
            if (selected.Provider.Name.Equals("FileSystem", StringComparison.OrdinalIgnoreCase))
                _lastFileSystemLocation = selected.ProviderPath;
        }
        return ToLocation(selected);
    }

    /// <summary>Returns the current location, or the retained location of a named drive.</summary>
    public ProviderLocation GetLocation(string? driveName = null)
    {
        var drive = driveName is null ? GetCurrentDrive() : GetDrive(driveName);
        var path = _locations.GetValueOrDefault(drive.Name) ?? drive.Root;
        return new ProviderLocation(drive.Name, drive.ProviderName, path, FormatDisplayPath(drive, path));
    }

    /// <summary>Returns a filesystem working directory suitable for a native child process.</summary>
    public string? GetNativeWorkingDirectory()
    {
        lock (_locationGate) return _lastFileSystemLocation;
    }

    /// <summary>Gets all items for ordered input paths while retaining per-path errors.</summary>
    public IReadOnlyList<ProviderPathResult<ProviderItem>> GetItems(
        IEnumerable<string> paths,
        bool literal = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var results = new List<ProviderPathResult<ProviderItem>>();
        long sequence = 0;
        foreach (var input in paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var matches = ResolvePaths(input, literal, cancellationToken: cancellationToken);
                foreach (var path in matches)
                {
                    var item = Require<IItemProvider>(path.Provider, "Item");
                    results.Add(new(sequence++, input,
                        Execute(() => item.GetItem(path, cancellationToken), input), null));
                }
            }
            catch (ProviderException exception)
            {
                results.Add(new(sequence++, input, null, exception.Error));
            }
        }
        return results;
    }

    /// <summary>Enumerates children through the resolved provider capability.</summary>
    public IReadOnlyList<ProviderItem> GetChildren(
        string path,
        bool recurse = false,
        string? filter = null,
        bool literal = false,
        bool force = false,
        CancellationToken cancellationToken = default)
        => EnumerateChildren(path, recurse, filter, literal, force, cancellationToken).ToArray();

    /// <summary>Streams children and releases the provider enumerator when consumers stop early.</summary>
    public IEnumerable<ProviderItem> EnumerateChildren(
        string path,
        bool recurse = false,
        string? filter = null,
        bool literal = false,
        bool force = false,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        foreach (var resolved in ResolvePaths(path, literal, cancellationToken: cancellationToken))
        {
            var container = Require<IContainerProvider>(resolved.Provider, "Container");
            foreach (var item in Stream(() => container.GetChildren(resolved, recurse, filter, force, cancellationToken), path,
                         cancellationToken)) yield return item;
        }
    }

    /// <summary>Reads item content through a provider capability.</summary>
    public IReadOnlyList<object?> ReadContent(
        string path,
        bool literal = false,
        CancellationToken cancellationToken = default)
        => EnumerateContent(path, literal, cancellationToken).ToArray();

    /// <summary>Streams content without buffering the complete item or input file.</summary>
    public IEnumerable<object?> EnumerateContent(
        string path,
        bool literal = false,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        foreach (var resolved in ResolvePaths(path, literal, cancellationToken: cancellationToken))
        {
            var provider = Require<IContentProvider>(resolved.Provider, "Content");
            foreach (var item in Stream(() => provider.ReadContent(resolved, cancellationToken), path,
                         cancellationToken)) yield return item;
        }
    }

    /// <summary>Writes item content through a provider capability.</summary>
    public void WriteContent(
        string path,
        IEnumerable<object?> content,
        bool append = false,
        bool literal = false,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var resolved = ResolvePath(path, literal, allowNonexistent: true);
        var provider = Require<IContentProvider>(resolved.Provider, "Content");
        Execute(() =>
        {
            provider.WriteContent(resolved, content, append, cancellationToken);
            return true;
        }, path);
    }

    /// <summary>Returns intrinsic properties through a provider capability.</summary>
    public IReadOnlyDictionary<string, object?> GetProperties(
        string path,
        bool literal = false,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var resolved = ResolvePath(path, literal);
        return Execute(() => Require<IPropertyProvider>(resolved.Provider, "Property")
            .GetProperties(resolved, cancellationToken), path);
    }

    /// <summary>Creates an item through its provider. Creation paths are literal.</summary>
    public ProviderItem CreateItem(string path, object? value = null, bool force = false,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var resolved = ResolvePath(path, literal: true, allowNonexistent: true);
        return Execute(() => Require<IItemProvider>(resolved.Provider, "Item")
            .CreateItem(resolved, value, force, cancellationToken), path);
    }

    /// <summary>Creates a literal container through an explicitly supported provider capability.</summary>
    public ProviderItem CreateContainer(string path, bool force = false, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var resolved = ResolvePath(path, literal: true, allowNonexistent: true);
        return Execute(() => Require<IContainerCreationProvider>(resolved.Provider, "ContainerCreation")
            .CreateContainer(resolved, force, cancellationToken), path);
    }

    /// <summary>Removes a literal item after the caller has authorized its side effects.</summary>
    public void RemoveItem(string path, bool recurse = false, bool force = false,
        CancellationToken cancellationToken = default)
        => Mutate<IItemProvider>(path, "Item", (provider, resolved) =>
            provider.RemoveItem(resolved, recurse, force, cancellationToken), cancellationToken);

    /// <summary>Clears an existing literal item's content.</summary>
    public void ClearContent(string path, CancellationToken cancellationToken = default)
        => Mutate<IContentProvider>(path, "Content", (provider, resolved) =>
            provider.ClearContent(resolved, cancellationToken), cancellationToken);

    /// <summary>Sets a property on a literal provider item.</summary>
    public void SetProperty(string path, string name, object? value, CancellationToken cancellationToken = default)
        => Mutate<IPropertyProvider>(path, "Property", (provider, resolved) =>
            provider.SetProperty(resolved, name, value, cancellationToken), cancellationToken);

    /// <summary>Creates a dynamic property on a literal provider item.</summary>
    public void CreateProperty(string path, string name, object? value, CancellationToken cancellationToken = default)
        => Mutate<IDynamicPropertyProvider>(path, "DynamicProperty", (provider, resolved) =>
            provider.CreateProperty(resolved, name, value, cancellationToken), cancellationToken);

    /// <summary>Removes a dynamic property from a literal provider item.</summary>
    public void RemoveProperty(string path, string name, CancellationToken cancellationToken = default)
        => Mutate<IDynamicPropertyProvider>(path, "DynamicProperty", (provider, resolved) =>
            provider.RemoveProperty(resolved, name, cancellationToken), cancellationToken);

    private void Mutate<T>(string path, string capability, Action<T, ResolvedProviderPath> action,
        CancellationToken cancellationToken) where T : class
    {
        cancellationToken.ThrowIfCancellationRequested();
        var resolved = ResolvePath(path, literal: true);
        Execute(() => { action(Require<T>(resolved.Provider, capability), resolved); return true; }, path);
    }

    private static IEnumerable<T> Stream<T>(Func<IEnumerable<T>> source, object? target,
        CancellationToken cancellationToken)
    {
        using var enumerator = Execute(() => source().GetEnumerator(), target);
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Execute(enumerator.MoveNext, target)) yield break;
            yield return enumerator.Current;
        }
    }

    /// <summary>Gets provider-supplied dynamic parameters after path resolution.</summary>
    public IReadOnlyList<ProviderDynamicParameter> GetDynamicParameters(
        string operation,
        string path,
        bool literal = false)
    {
        var resolved = ResolvePath(path, literal, allowNonexistent: true);
        return resolved.Provider is IDynamicParameterProvider dynamicProvider
            ? dynamicProvider.GetDynamicParameters(operation, resolved)
            : [];
    }

    internal IPowerShellProvider GetProvider(string name)
    {
        if (_providers.TryGetValue(name, out var provider)) return provider;
        throw Error("ProviderNotFound", ProviderErrorCategory.ProviderNotFound,
            $"Provider '{name}' was not found.", name);
    }

    internal ProviderDrive GetDrive(string name)
    {
        if (_drives.TryGetValue(name, out var drive)) return drive;
        throw Error("DriveNotFound", ProviderErrorCategory.DriveNotFound,
            $"Drive '{name}' was not found.", name);
    }

    internal static ProviderException Error(
        string id,
        ProviderErrorCategory category,
        string message,
        object? target,
        Exception? exception = null) => new(new ProviderErrorRecord(
            id, category, message, target, exception));

    internal static T Require<T>(IPowerShellProvider provider, string capability) where T : class =>
        provider as T ?? throw Error(
            $"ProviderCapabilityNotSupported,{provider.Name}",
            ProviderErrorCategory.NotSupported,
            $"Provider '{provider.Name}' does not support the {capability} capability.",
            provider.Name);

    private ProviderDrive GetCurrentDrive()
    {
        lock (_locationGate)
        {
            if (_currentDrive.Length != 0) return GetDrive(_currentDrive);
        }
        throw Error("CurrentDriveNotSet", ProviderErrorCategory.DriveNotFound,
            "No current provider drive is set.", null);
    }

    private ProviderDrive GetDefaultDrive(string providerName)
    {
        var provider = GetProvider(providerName);
        if (provider is PlatformProvider unavailable) unavailable.EnsureSupported();
        var drive = _drives.Values.Where(candidate =>
                candidate.ProviderName.Equals(providerName, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(candidate => candidate.IsDefault)
            .ThenBy(candidate => candidate.Name, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
        return drive ?? throw Error("ProviderHasNoDrive", ProviderErrorCategory.DriveNotFound,
            $"Provider '{providerName}' has no drive.", providerName);
    }

    private ProviderDrive GetFileSystemDrive(string path)
    {
        var root = Path.GetPathRoot(path)!;
        var existing = _drives.Values.FirstOrDefault(drive =>
            drive.ProviderName.Equals("FileSystem", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(drive.Root, root, OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
        if (existing is not null) return existing;
        lock (_locationGate)
        {
            var name = "FileSystem-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(root.ToUpperInvariant())))[..16];
            return _drives.TryGetValue(name, out existing) ? existing : NewDrive(name, "FileSystem", root);
        }
    }

    private static int FindDriveSeparator(string path)
    {
        var separator = path.IndexOf(':');
        return separator > 0 && !path[..separator].Contains('/') && !path[..separator].Contains('\\')
            ? separator : -1;
    }

    private static string CombineProviderPath(string parent, string child) =>
        parent.TrimEnd('/', '\\') + "/" + child.TrimStart('/', '\\');

    private static string FormatDisplayPath(ProviderDrive drive, string providerPath)
    {
        if (drive.ProviderName.Equals("FileSystem", StringComparison.OrdinalIgnoreCase))
            return providerPath;
        var relative = providerPath.TrimStart('/', '\\');
        return relative.Length == 0 ? drive.Name + ":" : drive.Name + ":" + relative;
    }

    private static ProviderLocation ToLocation(ResolvedProviderPath path) => new(
        path.Drive.Name,
        path.Provider.Name,
        path.ProviderPath,
        path.DisplayPath);

    private static T Execute<T>(Func<T> action, object? target)
    {
        try
        {
            return action();
        }
        catch (ProviderException) { throw; }
        catch (OperationCanceledException) { throw; }
        catch (UnauthorizedAccessException exception)
        {
            throw Error("ProviderAccessDenied", ProviderErrorCategory.AccessDenied,
                exception.Message, target, exception);
        }
        catch (FileNotFoundException exception)
        {
            throw Error("PathNotFound", ProviderErrorCategory.ItemNotFound,
                exception.Message, target, exception);
        }
        catch (DirectoryNotFoundException exception)
        {
            throw Error("PathNotFound", ProviderErrorCategory.ItemNotFound,
                exception.Message, target, exception);
        }
        catch (IOException exception)
        {
            throw Error("ProviderIOException", ProviderErrorCategory.InvalidOperation,
                exception.Message, target, exception);
        }
    }
}
