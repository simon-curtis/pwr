using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using Pwr.Language.Semantics;

namespace Pwr.Language.Runtime;

/// <summary>Lifecycle state of a module in an evaluation session.</summary>
public enum ModuleInitializationState : byte
{
    Initializing,
    Loaded,
    Failed,
    Removed,
}

/// <summary>Stable metadata for a script or manifest module loaded by PWR.</summary>
public sealed record ModuleInfo(
    string Name,
    Version Version,
    Guid? Guid,
    string RootPath,
    string? ManifestPath,
    string RootModule,
    IReadOnlyList<string> NestedModules,
    IReadOnlyList<string> RequiredModules,
    IReadOnlyList<string> ExportedFunctions,
    IReadOnlyList<string> ExportedAliases,
    IReadOnlyList<string> ExportedVariables,
    ModuleInitializationState State,
    IReadOnlyList<string> Diagnostics);

internal sealed class ModuleRuntime
{
    private static readonly ConcurrentDictionary<string, Lazy<IReadOnlyDictionary<string, string[]>>>
        SharedAutoloadCatalogs = new(StringComparer.Ordinal);
    private readonly EvaluationSession _session;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _importLocks;
    private readonly Dictionary<string, LoadedModule> _loaded;
    private readonly List<LoadedModule> _importOrder = [];
    private readonly object _stateGate = new();
    private readonly AsyncLocal<HashSet<string>?> _importChain = new();
    private readonly ConcurrentDictionary<string, byte> _negativeLookups =
        new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<string> _searchPaths = GetDefaultSearchPaths();
    private IReadOnlyDictionary<string, string[]>? _autoloadCatalog;
    private readonly AsyncLocal<ModuleLoadContext?> _loading = new();

    public ModuleRuntime(EvaluationSession session)
    {
        _session = session;
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        _importLocks = new ConcurrentDictionary<string, SemaphoreSlim>(comparer);
        _loaded = new Dictionary<string, LoadedModule>(comparer);
    }

    public IReadOnlyList<string> SearchPaths
    {
        get => _searchPaths;
        set
        {
            _searchPaths = value.Select(Path.GetFullPath).ToArray();
            _autoloadCatalog = null;
            _negativeLookups.Clear();
        }
    }

    public IReadOnlyList<ModuleInfo> GetModules()
    {
        lock (_stateGate)
            return _importOrder.Where(module => module.Info.State == ModuleInitializationState.Loaded)
                .Select(module => module.Info).ToArray();
    }

    public ModuleInfo Import(ModuleImportRequest request)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Name);
        var candidate = Discover(request);
        if (_importChain.Value?.Contains(candidate.Identity) == true)
            throw RuntimeErrorFactory.InvalidOperation($"Cyclic module dependency detected at '{candidate.Path}'.");
        var gate = _importLocks.GetOrAdd(candidate.Identity, _ => new SemaphoreSlim(1, 1));
        gate.Wait(_session.CancellationToken);
        try
        {
            LoadedModule? existing;
            lock (_stateGate) _ = _loaded.TryGetValue(candidate.Identity, out existing);
            if (existing is not null && !request.Force)
            {
                Publish(existing, request);
                return existing.Info;
            }
            if (existing is not null) Remove(existing.Info.Name);
            return Load(candidate, request).Info;
        }
        finally
        {
            gate.Release();
        }
    }

    public bool Remove(string name)
    {
        LoadedModule[] matches;
        lock (_stateGate)
        {
            matches = _importOrder.Where(module =>
                module.Info.State == ModuleInitializationState.Loaded &&
                module.Info.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToArray();
            foreach (var module in matches)
            {
                module.Info = module.Info with { State = ModuleInitializationState.Removed };
                _loaded.Remove(module.Identity);
                _importOrder.Remove(module);
            }
        }
        _negativeLookups.Clear();
        return matches.Length != 0;
    }

    public bool TryResolveFunction(string name, out SessionFunction function)
    {
        lock (_stateGate)
        {
            var separator = name.IndexOf('\\');
            if (separator < 0) separator = name.IndexOf('/');
            if (separator > 0)
            {
                var moduleName = name[..separator];
                var commandName = name[(separator + 1)..];
                var module = _importOrder.LastOrDefault(candidate =>
                    candidate.Info.State == ModuleInitializationState.Loaded &&
                    candidate.Info.Name.Equals(moduleName, StringComparison.OrdinalIgnoreCase));
                return TryResolveInModule(module, commandName, qualified: true, out function);
            }
            for (var index = _importOrder.Count - 1; index >= 0; index--)
            {
                var module = _importOrder[index];
                if (module.Info.State != ModuleInitializationState.Loaded || !module.Published) continue;
                if (!IsVisibleFrom(module.PublicationScope, _session.ModulePublicationScope)) continue;
                if (TryResolveInModule(module, name, qualified: false, out function)) return true;
            }
        }
        function = null!;
        return false;
    }

    public bool TryAutoload(string commandName, out SessionFunction function)
    {
        var preference = Convert.ToString(
            _session.GetVariable("$PSModuleAutoLoadingPreference"), CultureInfo.InvariantCulture) ?? "All";
        if (preference.Equals("None", StringComparison.OrdinalIgnoreCase) ||
            _negativeLookups.ContainsKey(commandName))
        {
            function = null!;
            return false;
        }
        var separator = commandName.IndexOf('\\');
        if (separator < 0) separator = commandName.IndexOf('/');
        if (separator > 0)
        {
            try
            {
                _ = Import(new ModuleImportRequest(commandName[..separator]));
                return TryResolveFunction(commandName, out function);
            }
            catch (ScriptThrowException)
            {
                _negativeLookups.TryAdd(commandName, 0);
                function = null!;
                return false;
            }
        }
        if (!preference.Equals("ModuleQualified", StringComparison.OrdinalIgnoreCase))
        {
            var catalog = GetAutoloadCatalog();
            if (catalog.TryGetValue(commandName, out var moduleNames))
            {
                foreach (var moduleName in moduleNames)
                {
                    try
                    {
                        _ = Import(new ModuleImportRequest(moduleName));
                        if (TryResolveFunction(commandName, out function)) return true;
                    }
                    catch (ScriptThrowException)
                    {
                    }
                }
            }
        }
        _negativeLookups.TryAdd(commandName, 0);
        function = null!;
        return false;
    }

    public void SetAlias(string name, string target)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(target);
        _session.ActiveScope.Aliases[name] = target;
    }

    public void SynchronizeExportedVariables(RuntimeScope scope)
    {
        lock (_stateGate)
        {
            var module = _importOrder.LastOrDefault(candidate => ReferenceEquals(candidate.Scope, scope));
            if (module?.PublicationScope is null) return;
            foreach (var name in module.ExportedVariables)
            {
                if (scope.Variables.TryGetValue(name, out var state))
                    module.PublicationScope.Variables[name] = state;
            }
        }
    }

    public void Export(
        IReadOnlyList<string> functions,
        IReadOnlyList<string> aliases,
        IReadOnlyList<string> variables)
    {
        if (_loading.Value is null)
            throw RuntimeErrorFactory.InvalidOperation("Export-ModuleMember can only be called from a module.");
        _loading.Value.ExplicitExports = true;
        _loading.Value.FunctionPatterns.AddRange(functions);
        _loading.Value.AliasPatterns.AddRange(aliases);
        _loading.Value.VariablePatterns.AddRange(variables);
    }

    private LoadedModule Load(ModuleCandidate candidate, ModuleImportRequest request)
    {
        var publicationScope = GetPublicationScope(request);
        var chain = _importChain.Value ??= new HashSet<string>(_loaded.Comparer);
        if (!chain.Add(candidate.Identity))
            throw RuntimeErrorFactory.InvalidOperation($"Cyclic module dependency detected at '{candidate.Path}'.");
        var scope = _session.CreateScope(RuntimeScopeKind.Module, candidate.Name, _session.RootScope);
        var context = new ModuleLoadContext();
        var previous = _loading.Value;
        _loading.Value = context;
        var loaded = new LoadedModule(candidate.Identity, scope, CreateInfo(candidate));
        try
        {
            using var moduleScope = _session.EnterScope(scope);
            if (candidate.Manifest is not null)
            {
                foreach (var required in candidate.Manifest.ModuleRequests("RequiredModules"))
                {
                    var resolved = LooksLikePath(required.Name)
                        ? required with { Name = ResolveContained(candidate.RootPath, required.Name) }
                        : required;
                    _ = Import(resolved);
                }
                foreach (var nested in candidate.Manifest.StringList("NestedModules"))
                    ExecuteModuleFile(ResolveContained(candidate.RootPath, nested), scope);
            }
            if (candidate.RootFile is not null) ExecuteModuleFile(candidate.RootFile, scope);

            IReadOnlyList<string> functionPatterns = context.ExplicitExports ? context.FunctionPatterns : ["*"];
            IReadOnlyList<string> aliasPatterns = context.ExplicitExports ? context.AliasPatterns : ["*"];
            IReadOnlyList<string> variablePatterns = context.ExplicitExports ? context.VariablePatterns : [];
            var manifestFunctions = candidate.Manifest?.OptionalStringList("FunctionsToExport");
            var manifestAliases = candidate.Manifest?.OptionalStringList("AliasesToExport");
            var manifestVariables = candidate.Manifest?.OptionalStringList("VariablesToExport");
            loaded.ExportedFunctions.UnionWith(scope.Functions.Keys.Where(name =>
                Matches(functionPatterns, name) && (manifestFunctions is null || Matches(manifestFunctions, name))));
            loaded.ExportedAliases.UnionWith(scope.Aliases.Keys.Where(name =>
                Matches(aliasPatterns, name) && (manifestAliases is null || Matches(manifestAliases, name))));
            loaded.ExportedVariables.UnionWith(scope.Variables.Keys.Where(name =>
                Matches(variablePatterns, name) && (manifestVariables is null || Matches(manifestVariables, name))));
            loaded.Info = loaded.Info with
            {
                ExportedFunctions = loaded.ExportedFunctions.Order(StringComparer.OrdinalIgnoreCase).ToArray(),
                ExportedAliases = loaded.ExportedAliases.Order(StringComparer.OrdinalIgnoreCase).ToArray(),
                ExportedVariables = loaded.ExportedVariables.Order(StringComparer.OrdinalIgnoreCase).ToArray(),
                State = ModuleInitializationState.Loaded,
            };
            lock (_stateGate)
            {
                _loaded[candidate.Identity] = loaded;
                _importOrder.Add(loaded);
            }
            _negativeLookups.Clear();
            Publish(loaded, request, publicationScope);
            return loaded;
        }
        catch (Exception exception)
        {
            loaded.Info = loaded.Info with
            {
                State = ModuleInitializationState.Failed,
                Diagnostics = [exception.Message],
            };
            throw;
        }
        finally
        {
            _loading.Value = previous;
            chain.Remove(candidate.Identity);
            if (chain.Count == 0) _importChain.Value = null;
        }
    }

    private void ExecuteModuleFile(string path, RuntimeScope scope)
    {
        if (!Path.GetExtension(path).Equals(".psm1", StringComparison.OrdinalIgnoreCase) &&
            !Path.GetExtension(path).Equals(".ps1", StringComparison.OrdinalIgnoreCase))
        {
            throw RuntimeErrorFactory.InvalidOperation(
                $"Binary module '{path}' is unsupported; PWR requires a public adapter contract.");
        }
        using var lease = _session.EnterScope(scope);
        using var compilation = Compilation.CreateScript(File.ReadAllText(path), filePath: path);
        var result = compilation.Evaluate(_session);
        if (result.Diagnostics.Count != 0)
            throw RuntimeErrorFactory.InvalidOperation(string.Join("; ", result.Diagnostics.Select(item => item.Message)));
        if (result.ErrorOutput.Count != 0)
            throw RuntimeErrorFactory.InvalidOperation(string.Join("; ", result.ErrorOutput));
    }

    private void Publish(LoadedModule module, ModuleImportRequest request)
        => Publish(module, request, GetPublicationScope(request));

    private RuntimeScope GetPublicationScope(ModuleImportRequest request)
    {
        if (request.Global) return _session.RootScope;
        if (request.Local) return _session.ModulePublicationScope;
        return _session.ActiveScope.Kind == RuntimeScopeKind.Module
            ? _session.ActiveScope
            : _session.RootScope;
    }

    private void Publish(LoadedModule module, ModuleImportRequest request, RuntimeScope publicationScope)
    {
        module.Published = true;
        module.PublicationScope = publicationScope;
        module.Prefix = request.Prefix ?? string.Empty;
        module.NoClobber = request.NoClobber;
        foreach (var variable in module.ExportedVariables)
        {
            if (module.Scope.Variables.TryGetValue(variable, out var state))
                _session.RootScope.Variables[variable] = state;
        }
    }

    private bool TryResolveInModule(
        LoadedModule? module,
        string requestedName,
        bool qualified,
        out SessionFunction function)
    {
        if (module is null)
        {
            function = null!;
            return false;
        }
        if (!qualified && module.NoClobber &&
            (_session.HasRegisteredCommand(requestedName) ||
             _session.RootScope.Functions.ContainsKey(requestedName)))
        {
            function = null!;
            return false;
        }
        var name = requestedName;
        if (module.Prefix.Length != 0)
        {
            var dash = requestedName.IndexOf('-');
            if (dash < 0 || !requestedName.AsSpan(dash + 1).StartsWith(module.Prefix,
                    StringComparison.OrdinalIgnoreCase))
            {
                function = null!;
                return false;
            }
            name = requestedName[..(dash + 1)] + requestedName[(dash + 1 + module.Prefix.Length)..];
        }
        if (module.ExportedAliases.Contains(name) && module.Scope.Aliases.TryGetValue(name, out var target))
        {
            if (module.Scope.Functions.TryGetValue(target, out function!)) return true;
            name = target;
        }
        if (module.ExportedFunctions.Contains(name) && module.Scope.Functions.TryGetValue(name, out function!))
            return true;
        function = null!;
        return false;
    }

    private static bool IsVisibleFrom(RuntimeScope? publicationScope, RuntimeScope currentScope)
    {
        if (publicationScope is null) return false;
        for (var scope = currentScope; scope is not null; scope = scope.Parent)
        {
            if (ReferenceEquals(scope, publicationScope)) return true;
        }
        return false;
    }

    private ModuleCandidate Discover(ModuleImportRequest request)
    {
        if (LooksLikePath(request.Name)) return CandidateFromPath(Path.GetFullPath(request.Name), request);
        var candidates = new List<ModuleCandidate>();
        foreach (var searchPath in SearchPaths)
        {
            var moduleDirectory = Path.Combine(searchPath, request.Name);
            if (!Directory.Exists(moduleDirectory)) continue;
            AddCandidateIfExists(candidates, Path.Combine(moduleDirectory, request.Name + ".psd1"), request);
            AddCandidateIfExists(candidates, Path.Combine(moduleDirectory, request.Name + ".psm1"), request);
            foreach (var versionDirectory in Directory.EnumerateDirectories(moduleDirectory))
            {
                if (!Version.TryParse(Path.GetFileName(versionDirectory), out _)) continue;
                AddCandidateIfExists(candidates, Path.Combine(versionDirectory, request.Name + ".psd1"), request);
                AddCandidateIfExists(candidates, Path.Combine(versionDirectory, request.Name + ".psm1"), request);
            }
        }
        var selected = candidates.Where(candidate => VersionAllowed(candidate.Version, request))
            .OrderByDescending(candidate => candidate.Version).ThenBy(candidate => candidate.Path).FirstOrDefault();
        return selected ?? throw RuntimeErrorFactory.CommandNotFound($"Module '{request.Name}' was not found.");
    }

    private static void AddCandidateIfExists(
        List<ModuleCandidate> candidates,
        string path,
        ModuleImportRequest request)
    {
        if (File.Exists(path)) candidates.Add(CandidateFromPath(Path.GetFullPath(path), request));
    }

    private static ModuleCandidate CandidateFromPath(string path, ModuleImportRequest request)
    {
        if (!File.Exists(path)) throw RuntimeErrorFactory.CommandNotFound($"Module '{path}' was not found.");
        var extension = Path.GetExtension(path);
        if (extension.Equals(".psm1", StringComparison.OrdinalIgnoreCase))
        {
            var name = Path.GetFileNameWithoutExtension(path);
            var root = Path.GetDirectoryName(path)!;
            var scriptVersion = Version.TryParse(Path.GetFileName(root), out var folderVersion)
                ? folderVersion : new Version(0, 0);
            return new ModuleCandidate(Canonical(path), path, name, root, scriptVersion, null, path);
        }
        if (!extension.Equals(".psd1", StringComparison.OrdinalIgnoreCase))
            throw RuntimeErrorFactory.InvalidOperation($"Unsupported module type '{extension}'.");
        var manifest = ConstrainedManifest.Parse(File.ReadAllText(path));
        var rootPath = Path.GetDirectoryName(path)!;
        var nameFromManifest = Path.GetFileNameWithoutExtension(path);
        var version = manifest.Version("ModuleVersion") ?? new Version(0, 0);
        var rootName = manifest.String("RootModule") ?? string.Empty;
        var rootFile = rootName.Length == 0 ? null : ResolveContained(rootPath, rootName);
        return new ModuleCandidate(Canonical(path), path, nameFromManifest, rootPath, version, manifest, rootFile);
    }

    private static ModuleInfo CreateInfo(ModuleCandidate candidate) => new(
        candidate.Name,
        candidate.Version,
        candidate.Manifest?.Guid("GUID"),
        candidate.RootPath,
        candidate.Manifest is null ? null : candidate.Path,
        candidate.RootFile is null ? string.Empty : Path.GetFileName(candidate.RootFile),
        candidate.Manifest?.StringList("NestedModules") ?? [],
        candidate.Manifest?.StringList("RequiredModules") ?? [],
        [], [], [], ModuleInitializationState.Initializing, []);

    private static bool Matches(IReadOnlyList<string> patterns, string name) => patterns.Any(pattern =>
        System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(pattern, name, ignoreCase: true));

    private static bool VersionAllowed(Version version, ModuleImportRequest request) =>
        (request.RequiredVersion is null || version == request.RequiredVersion) &&
        (request.MinimumVersion is null || version >= request.MinimumVersion) &&
        (request.MaximumVersion is null || version <= request.MaximumVersion);

    private static bool LooksLikePath(string value) => Path.IsPathRooted(value) ||
        value.Contains(Path.DirectorySeparatorChar) || value.Contains(Path.AltDirectorySeparatorChar) ||
        Path.HasExtension(value);

    private static string ResolveContained(string root, string relative)
    {
        if (Path.IsPathRooted(relative))
            throw RuntimeErrorFactory.InvalidOperation("Module manifests cannot reference rooted component paths.");
        var components = relative.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);
        if (components.Any(component => component is "." or ".."))
            throw RuntimeErrorFactory.InvalidOperation("A module component cannot traverse outside its module root.");
        var canonicalRoot = ResolveLink(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var path = canonicalRoot.TrimEnd(Path.DirectorySeparatorChar);
        foreach (var component in components) path = ResolveLink(Path.Combine(path, component));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!path.StartsWith(canonicalRoot, comparison))
            throw RuntimeErrorFactory.InvalidOperation("A module component cannot escape its module root.");
        if (!File.Exists(path)) throw RuntimeErrorFactory.CommandNotFound($"Module component '{relative}' was not found.");
        return path;
    }

    private static string Canonical(string path) => ResolveLink(path);

    private static string ResolveLink(string path)
    {
        var fullPath = Path.GetFullPath(path);
        FileSystemInfo info = Directory.Exists(fullPath)
            ? new DirectoryInfo(fullPath)
            : new FileInfo(fullPath);
        return info.LinkTarget is null
            ? fullPath
            : info.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? fullPath;
    }

    private static string[] GetDefaultSearchPaths() =>
        (Environment.GetEnvironmentVariable("PSModulePath") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private IReadOnlyDictionary<string, string[]> GetAutoloadCatalog()
    {
        if (_autoloadCatalog is not null) return _autoloadCatalog;
        var key = string.Join(Path.PathSeparator, SearchPaths.Select(Path.GetFullPath));
        var lazy = SharedAutoloadCatalogs.GetOrAdd(key, _ => new Lazy<IReadOnlyDictionary<string, string[]>>(
            () => BuildAutoloadCatalog(SearchPaths), LazyThreadSafetyMode.ExecutionAndPublication));
        return _autoloadCatalog = lazy.Value;
    }

    private static Dictionary<string, string[]> BuildAutoloadCatalog(IReadOnlyList<string> searchPaths)
    {
        var catalog = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in searchPaths)
        {
            if (!Directory.Exists(root)) continue;
            foreach (var directory in Directory.EnumerateDirectories(root).Order())
            {
                var moduleName = Path.GetFileName(directory);
                foreach (var file in EnumerateModuleEntryFiles(directory, moduleName))
                {
                    foreach (var command in ReadPotentialExports(file))
                    {
                        if (!catalog.TryGetValue(command, out var modules))
                            catalog.Add(command, modules = []);
                        if (!modules.Contains(moduleName, StringComparer.OrdinalIgnoreCase)) modules.Add(moduleName);
                    }
                }
            }
        }
        return catalog.ToDictionary(
            pair => pair.Key,
            pair => pair.Value.ToArray(),
            StringComparer.OrdinalIgnoreCase);
    }

    private static IEnumerable<string> EnumerateModuleEntryFiles(string directory, string moduleName)
    {
        var directManifest = Path.Combine(directory, moduleName + ".psd1");
        var directScript = Path.Combine(directory, moduleName + ".psm1");
        if (File.Exists(directManifest)) yield return directManifest;
        else if (File.Exists(directScript)) yield return directScript;
        foreach (var versionDirectory in Directory.EnumerateDirectories(directory))
        {
            if (!Version.TryParse(Path.GetFileName(versionDirectory), out _)) continue;
            var manifest = Path.Combine(versionDirectory, moduleName + ".psd1");
            var script = Path.Combine(versionDirectory, moduleName + ".psm1");
            if (File.Exists(manifest)) yield return manifest;
            else if (File.Exists(script)) yield return script;
        }
    }

    private static IEnumerable<string> ReadPotentialExports(string file)
    {
        var script = file;
        if (Path.GetExtension(file).Equals(".psd1", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var manifest = ConstrainedManifest.Parse(File.ReadAllText(file));
                var exports = manifest.OptionalStringList("FunctionsToExport");
                if (exports is not null && exports.All(pattern => !pattern.Contains('*') && !pattern.Contains('?')))
                    return exports;
                var rootModule = manifest.String("RootModule");
                if (string.IsNullOrEmpty(rootModule)) return [];
                script = ResolveContained(Path.GetDirectoryName(file)!, rootModule);
            }
            catch (ScriptThrowException) { return []; }
        }
        if (!Path.GetExtension(script).Equals(".psm1", StringComparison.OrdinalIgnoreCase)) return [];
        return System.Text.RegularExpressions.Regex.Matches(
                File.ReadAllText(script), @"(?im)^\s*function\s+([\w-]+)")
            .Select(match => match.Groups[1].Value).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private sealed class LoadedModule(string identity, RuntimeScope scope, ModuleInfo info)
    {
        public string Identity { get; } = identity;
        public RuntimeScope Scope { get; } = scope;
        public ModuleInfo Info { get; set; } = info;
        public HashSet<string> ExportedFunctions { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> ExportedAliases { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> ExportedVariables { get; } = new(StringComparer.OrdinalIgnoreCase);
        public bool Published { get; set; }
        public RuntimeScope? PublicationScope { get; set; }
        public string Prefix { get; set; } = string.Empty;
        public bool NoClobber { get; set; }
    }

    private sealed class ModuleLoadContext
    {
        public bool ExplicitExports { get; set; }
        public List<string> FunctionPatterns { get; } = [];
        public List<string> AliasPatterns { get; } = [];
        public List<string> VariablePatterns { get; } = [];
    }

    private sealed record ModuleCandidate(
        string Identity,
        string Path,
        string Name,
        string RootPath,
        Version Version,
        ConstrainedManifest? Manifest,
        string? RootFile);
}

/// <summary>Options controlling script or manifest module discovery and publication.</summary>
public sealed record ModuleImportRequest(
    string Name,
    Version? MinimumVersion = null,
    Version? MaximumVersion = null,
    Version? RequiredVersion = null,
    string? Prefix = null,
    bool NoClobber = false,
    bool Force = false,
    bool Global = false,
    bool PassThru = false,
    bool Local = false);

internal sealed class ConstrainedManifest
{
    private readonly Dictionary<string, object?> _values;

    private ConstrainedManifest(Dictionary<string, object?> values) => _values = values;

    public static ConstrainedManifest Parse(string text)
    {
        if (text.Contains("$(`", StringComparison.Ordinal) || text.Contains("$(", StringComparison.Ordinal) ||
            text.Contains('&'))
            throw RuntimeErrorFactory.InvalidOperation("A module manifest must contain constrained data only.");
        return new ConstrainedManifest(new ManifestParser(text).Parse());
    }

    public string? String(string key) => _values.TryGetValue(key, out var value) ? value as string : null;
    public Version? Version(string key) => System.Version.TryParse(String(key), out var value) ? value : null;
    public Guid? Guid(string key) => System.Guid.TryParse(String(key), out var value) ? value : null;
    public IReadOnlyList<string> StringList(string key) => OptionalStringList(key) ?? [];
    public IReadOnlyList<ModuleImportRequest> ModuleRequests(string key)
    {
        if (!_values.TryGetValue(key, out var value) || value is null) return [];
        var items = value is object?[] array ? array : [value];
        return items.Select(item => item switch
        {
            string name => new ModuleImportRequest(name),
            Dictionary<string, object?> table when table.TryGetValue("ModuleName", out var moduleName) =>
                new ModuleImportRequest(
                    Convert.ToString(moduleName, CultureInfo.InvariantCulture) ?? string.Empty,
                    MinimumVersion: ParseVersion(table.GetValueOrDefault("ModuleVersion")),
                    MaximumVersion: ParseVersion(table.GetValueOrDefault("MaximumVersion")),
                    RequiredVersion: ParseVersion(table.GetValueOrDefault("RequiredVersion"))),
            _ => throw RuntimeErrorFactory.InvalidOperation(
                $"Manifest key '{key}' requires module names or constrained module specifications."),
        }).ToArray();
    }
    public IReadOnlyList<string>? OptionalStringList(string key)
    {
        if (!_values.TryGetValue(key, out var value)) return null;
        return value switch
        {
            null => [],
            string scalar => [scalar],
            object?[] items => items.Select(item => item switch
            {
                string text => text,
                Dictionary<string, object?> table when table.TryGetValue("ModuleName", out var name) =>
                    Convert.ToString(name, CultureInfo.InvariantCulture) ?? string.Empty,
                _ => throw RuntimeErrorFactory.InvalidOperation($"Manifest key '{key}' requires string values."),
            }).ToArray(),
            _ => throw RuntimeErrorFactory.InvalidOperation($"Manifest key '{key}' requires string values."),
        };
    }

    private static Version? ParseVersion(object? value) =>
        System.Version.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), out var version)
            ? version : null;

    private sealed class ManifestParser(string source)
    {
        private int _position;

        public Dictionary<string, object?> Parse()
        {
            Skip();
            Expect('@');
            var result = ParseTable();
            Skip();
            if (_position != source.Length)
                throw RuntimeErrorFactory.InvalidOperation("Unexpected executable content after module manifest data.");
            return result;
        }

        private Dictionary<string, object?> ParseTable()
        {
            Expect('{');
            var result = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            while (true)
            {
                Skip();
                if (Take('}')) return result;
                var key = ParseIdentifier();
                Skip();
                Expect('=');
                result[key] = ParseValue();
                Skip();
                _ = Take(';');
            }
        }

        private object? ParseValue()
        {
            Skip();
            if (Peek() is '\'' or '"') return ParseString();
            if (Take('@'))
            {
                Skip();
                if (Peek() == '{') return ParseTable();
                Expect('(');
                return ParseArray();
            }
            if (Take('(')) return ParseArray();
            var token = ParseToken();
            if (token.Equals("$null", StringComparison.OrdinalIgnoreCase)) return null;
            if (token.Equals("$true", StringComparison.OrdinalIgnoreCase)) return true;
            if (token.Equals("$false", StringComparison.OrdinalIgnoreCase)) return false;
            if (token.Length != 0 && token.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '-' or '_'))
                return token;
            throw RuntimeErrorFactory.InvalidOperation($"Unsupported manifest value '{token}'.");
        }

        private object?[] ParseArray()
        {
            var items = new List<object?>();
            while (true)
            {
                Skip();
                if (Take(')')) return items.ToArray();
                items.Add(ParseValue());
                Skip();
                if (Take(')')) return items.ToArray();
                Expect(',');
            }
        }

        private string ParseString()
        {
            var quote = source[_position++];
            var builder = new StringBuilder();
            while (_position < source.Length)
            {
                var current = source[_position++];
                if (current == quote)
                {
                    if (_position < source.Length && source[_position] == quote)
                    {
                        builder.Append(quote);
                        _position++;
                        continue;
                    }
                    return builder.ToString();
                }
                builder.Append(current);
            }
            throw RuntimeErrorFactory.InvalidOperation("Unterminated string in module manifest.");
        }

        private string ParseIdentifier()
        {
            var start = _position;
            while (_position < source.Length &&
                (char.IsAsciiLetterOrDigit(source[_position]) || source[_position] == '_')) _position++;
            if (_position == start) throw RuntimeErrorFactory.InvalidOperation("Expected a manifest key.");
            return source[start.._position];
        }

        private string ParseToken()
        {
            var start = _position;
            while (_position < source.Length && !char.IsWhiteSpace(source[_position]) &&
                source[_position] is not (',' or ';' or ')' or '}')) _position++;
            return source[start.._position];
        }

        private void Skip()
        {
            while (_position < source.Length)
            {
                if (char.IsWhiteSpace(source[_position])) { _position++; continue; }
                if (source[_position] != '#') return;
                while (_position < source.Length && source[_position] is not ('\r' or '\n')) _position++;
            }
        }

        private char Peek() => _position < source.Length ? source[_position] : '\0';
        private bool Take(char value)
        {
            if (Peek() != value) return false;
            _position++;
            return true;
        }
        private void Expect(char value)
        {
            Skip();
            if (!Take(value)) throw RuntimeErrorFactory.InvalidOperation($"Expected '{value}' in module manifest.");
        }
    }
}
