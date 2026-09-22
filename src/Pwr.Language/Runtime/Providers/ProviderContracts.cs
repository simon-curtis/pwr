namespace Pwr.Language.Runtime.Providers;

/// <summary>Stable categories for provider failures exposed to hosts and commands.</summary>
public enum ProviderErrorCategory : byte
{
    InvalidPath,
    DriveNotFound,
    ProviderNotFound,
    ItemNotFound,
    ItemAlreadyExists,
    AccessDenied,
    NotSupported,
    InvalidOperation,
    OperationStopped,
}

/// <summary>Structured provider failure preserving a stable identifier and target.</summary>
public sealed record ProviderErrorRecord(
    string Id,
    ProviderErrorCategory Category,
    string Message,
    object? TargetObject = null,
    Exception? Exception = null);

/// <summary>Exception carrying a structured provider error record.</summary>
public sealed class ProviderException : Exception
{
    public ProviderException(ProviderErrorRecord error)
        : base(error.Message, error.Exception)
    {
        Error = error;
    }

    public ProviderErrorRecord Error { get; }
}

/// <summary>One provider registered in a session.</summary>
public interface IPowerShellProvider
{
    string Name { get; }
    string Description { get; }
    StringComparer PathComparer { get; }
}

/// <summary>Reads, creates, updates, and removes provider items.</summary>
public interface IItemProvider
{
    ProviderItem GetItem(ResolvedProviderPath path, CancellationToken cancellationToken = default);
    ProviderItem CreateItem(
        ResolvedProviderPath path,
        object? value,
        bool force,
        CancellationToken cancellationToken = default);
    void RemoveItem(
        ResolvedProviderPath path,
        bool recurse,
        bool force,
        CancellationToken cancellationToken = default);
}

/// <summary>Enumerates and identifies provider containers.</summary>
public interface IContainerProvider
{
    bool IsContainer(ResolvedProviderPath path, CancellationToken cancellationToken = default);
    IEnumerable<ProviderItem> GetChildren(
        ResolvedProviderPath path,
        bool recurse,
        string? filter,
        bool force = false,
        CancellationToken cancellationToken = default);
}

/// <summary>Creates provider containers without treating them as content items.</summary>
public interface IContainerCreationProvider
{
    ProviderItem CreateContainer(ResolvedProviderPath path, bool force,
        CancellationToken cancellationToken = default);
}

/// <summary>Owns provider-specific path combination, parent, home, and wildcard rules.</summary>
public interface INavigationProvider
{
    string NormalizePath(ProviderDrive drive, string path, string currentPath, bool allowNonexistent);
    string GetParentPath(ProviderDrive drive, string path);
    string GetChildName(ProviderDrive drive, string path);
    string? GetHomePath(ProviderDrive drive);
    IEnumerable<string> ExpandPath(
        ProviderDrive drive,
        string path,
        CancellationToken cancellationToken = default);
}

/// <summary>Reads and writes provider item content.</summary>
public interface IContentProvider
{
    IEnumerable<object?> ReadContent(
        ResolvedProviderPath path,
        CancellationToken cancellationToken = default);
    void WriteContent(
        ResolvedProviderPath path,
        IEnumerable<object?> content,
        bool append,
        CancellationToken cancellationToken = default);
    void ClearContent(ResolvedProviderPath path, CancellationToken cancellationToken = default);
}

/// <summary>Reads and writes intrinsic provider item properties.</summary>
public interface IPropertyProvider
{
    IReadOnlyDictionary<string, object?> GetProperties(
        ResolvedProviderPath path,
        CancellationToken cancellationToken = default);
    void SetProperty(
        ResolvedProviderPath path,
        string name,
        object? value,
        CancellationToken cancellationToken = default);
}

/// <summary>Adds and removes provider-defined dynamic properties.</summary>
public interface IDynamicPropertyProvider
{
    void CreateProperty(
        ResolvedProviderPath path,
        string name,
        object? value,
        CancellationToken cancellationToken = default);
    void RemoveProperty(
        ResolvedProviderPath path,
        string name,
        CancellationToken cancellationToken = default);
}

/// <summary>Returns provider security metadata without assuming an ACL model.</summary>
public interface ISecurityProvider
{
    object? GetSecurityDescriptor(
        ResolvedProviderPath path,
        CancellationToken cancellationToken = default);
}

/// <summary>Advertises native filtering support.</summary>
public interface IFilterProvider
{
    bool SupportsFilter(string operation);
}

/// <summary>Advertises transaction-adjacent operation semantics.</summary>
public interface ITransactionAdjacentProvider
{
    bool SupportsTransactions { get; }
}

/// <summary>Validates provider-specific drive creation and removal.</summary>
public interface IDriveLifecycleProvider
{
    void Mount(ProviderDrive drive);
    void Unmount(ProviderDrive drive);
}

/// <summary>Supplies parameters after a provider path has been resolved.</summary>
public interface IDynamicParameterProvider
{
    IReadOnlyList<ProviderDynamicParameter> GetDynamicParameters(
        string operation,
        ResolvedProviderPath path);
}

/// <summary>Metadata for one provider-supplied dynamic command parameter.</summary>
public sealed record ProviderDynamicParameter(
    string Name,
    string TypeName,
    bool Mandatory = false,
    IReadOnlyList<string>? Aliases = null,
    object? DefaultValue = null);

/// <summary>A session-scoped drive backed by a provider data store.</summary>
public sealed record ProviderDrive(
    string Name,
    string ProviderName,
    string Root,
    string Description = "",
    string? Home = null,
    bool IsDefault = false);

/// <summary>A provider-neutral path after drive and relative-location resolution.</summary>
public sealed record ResolvedProviderPath(
    IPowerShellProvider Provider,
    ProviderDrive Drive,
    string ProviderPath,
    string DisplayPath,
    string OriginalPath,
    bool HadWildcards,
    bool WasLiteral);

/// <summary>A provider item with provider-neutral identity and native value.</summary>
public sealed record ProviderItem(
    string Name,
    string Path,
    string ProviderName,
    string DriveName,
    bool IsContainer,
    object? Value,
    IReadOnlyDictionary<string, object?>? Properties = null);

/// <summary>One ordered success or non-terminating provider failure.</summary>
public sealed record ProviderPathResult<T>(
    long Sequence,
    string InputPath,
    T? Value,
    ProviderErrorRecord? Error)
{
    public bool Succeeded => Error is null;
}

/// <summary>The current location retained by one evaluation session.</summary>
public sealed record ProviderLocation(
    string DriveName,
    string ProviderName,
    string ProviderPath,
    string DisplayPath);

/// <summary>Detached public certificate metadata; no certificate handle or private key is retained.</summary>
public sealed record ProviderCertificateInfo(
    string Subject, string Issuer, string Thumbprint, DateTime NotBefore, DateTime NotAfter,
    bool HasPrivateKey);
