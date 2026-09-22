# WI-04: Implement providers and drives

Status: in progress. The host API checkpoint below does not close this item.

## Outcome

Commands operate over a provider-neutral path and item model with compatible
drives, locations, wildcard/literal paths, navigation, content, properties, and
structured errors.

## Provider contracts

- Define capabilities rather than one giant interface: item, container,
  navigation, content reader/writer, property, dynamic property, security,
  filter, transaction-adjacent, and drive lifecycle capabilities.
- Model provider-qualified, drive-qualified, rooted, relative, home, current,
  parent, child, wildcard, and literal paths without normalizing away provider
  semantics.
- Separate path parsing/resolution from item operations. Return a resolved path
  object containing provider, drive, provider path, display path, and wildcard
  origin.
- Maintain current location per runspace, not as a process-wide directory.
  Synchronize the process current directory only where native-command semantics
  require it and serialize that unsafe boundary.
- Define dynamic parameters as provider-supplied metadata that participates in
  command binding before execution.
- Use structured provider exceptions/error records with stable IDs, target
  objects, and non-terminating per-path behavior.

## Initial providers

- `FileSystem`: files/directories, streams, content, properties, filters,
  recursion, links, force, platform casing, and safe canonicalization.
- `Environment`: process environment variables with platform casing rules.
- `Variable`, `Function`, and `Alias`: backed by the new scope/module runtime.
- `Registry`: Windows-only with an explicit unsupported-platform error elsewhere.
- `Certificate`: capability-gated and platform-specific; do not fake mutable
  operations unavailable from maintained platform APIs.

## Required tests

- Drive creation/removal, current-location isolation, relative/absolute/provider
  paths, `..`, home, wildcard escaping, literal paths, and multiple matches.
- File/directory/content/property operations over temporary roots, including
  Unicode names, links, access denied, concurrent removal, and cancellation.
- Path traversal and symlink escape tests for operations constrained to a root.
- Environment/Variable/Function/Alias providers reflect live runspace/module
  state and honor scope visibility.
- Windows Registry/Certificate fixtures are platform-guarded; Unix produces
  stable unsupported-provider errors.
- Provider failures preserve pipeline ordering and continue other input paths
  when non-terminating.

## Exit criteria

- Provider commands in WI-07 use only public provider/runtime contracts.
- No provider operation assumes filesystem syntax for non-filesystem drives.
- Drives and locations remain correct across REPL submissions and isolated
  runspaces.

## Primary reference

- [about_Providers](https://learn.microsoft.com/en-us/powershell/module/microsoft.powershell.core/about/about_providers?view=powershell-7.5)

## Host API checkpoint — 2026-09-22

Implemented and tested:

- Initial filesystem location, default Windows drive letters, Temp/HKCU drives,
  provider-qualified Registry roots, and retained native working directory when
  switching to another provider.
- Wildcards over directory segments, sets/ranges, escapes and literal backticks;
  unmatched wildcard paths produce no records.
- Streaming child/content APIs with early-disposal behavior, cancellation before
  truncation, and structured deferred file-not-found errors.
- Physical path checks for wildcard results, recursive enumeration, and paths
  changed to links after resolution. Directory recursion does not follow links.
- File/container creation, hidden/system enumeration with Force, null-variable
  removal, and public item/content/property mutation entry points.
- Registry keys and values through maintained platform APIs, tested under a
  unique current-user key. User properties named ValueCount are preserved.
- Certificate browsing returns detached public metadata and releases certificate
  handles, including when a caller stops enumerating early.

The official [FileSystem provider documentation](https://learn.microsoft.com/en-us/powershell/module/microsoft.powershell.core/about/about_filesystem_provider?view=powershell-7.6)
and [Registry provider documentation](https://learn.microsoft.com/en-us/powershell/module/microsoft.powershell.core/about/about_registry_provider?view=powershell-7.6)
inform this implementation. The executable
[`Probe-ProviderCompatibility.ps1`](../../scripts/Probe-ProviderCompatibility.ps1)
records same-machine PowerShell 7.6 results in
[`provider-probes.json`](provider-probes.json). Regression coverage is in
[`ProviderRuntimeTests.cs`](../../tests/Pwr.Language.Tests/ProviderRuntimeTests.cs).

Validation: 343 Release tests passed, no skips or failures; the 100,000-case
parser/runtime corpus passed in 3.8 seconds. Release builds have zero warnings
and errors. NuGet direct/transitive vulnerability and deprecation audits are
clean. The extension's vulnerable brace-expansion 5.0.7 dependency was upgraded
to 5.0.12; npm audits and TypeScript/client compilation passed.

Fresh win-x64 Release publish, same machine and POWER plan, using the
diagnostic-free 7,121-byte `editors/vscode/test-fixtures/large-demo.ps1`:

| Measurement | Result |
|---|---|
| PWR startup + parse median / P95 | 147.15 / 174.96 ms |
| pwsh startup + parse median / P95 | 381.03 / 914.61 ms |
| Median speedup | 2.59x |
| Sustained parse | 0.096 ms; 96,992 B/parse |
| Complete document analysis | 9.474 ms; 1,335,954 B/analysis |
| Numeric portable VM median / P95 | 0.252 / 0.283 ms; 656 B/execution |
| Numeric CLR-JIT median / P95 | 0.006 / 0.007 ms; 400 B/execution |
| CPython 3.13.13 median / P95 | 0.412 / 0.458 ms |

Numeric measurements use 10,000 loop iterations, warmup 100, measured 1,000;
the portable VM's median speedup was 1.63x. Process results have substantial
tail-latency noise; these numbers make no general command-performance claim.

The new `--profile-provider --records 1000 --warmup 10 --iterations 100`
benchmark excludes fixture setup but includes provider filesystem I/O:

| Operation | Median / P95 (ms) | B/operation |
|---|---:|---:|
| Enumerate first 10 children | 0.577 / 0.622 | 15,920 |
| Read first 10 content lines | 0.255 / 0.299 | 12,272 |
| Enumerate all 1,001 children | 23.545 / 25.488 | 1,205,144 |
| Resolve 1,000 wildcard matches | 43.279 / 79.820 | 758,771 |

This establishes a provider checkpoint measurement, not a comparison against
the previous committed implementation or a claim of a subsystem speedup.

## Remaining before closure

- Function creation/replacement and complete scope-aware provider mutation.
- Full content/stream/encoding options, recursive Force semantics, and command
  dynamic-parameter binding through the shared invocation substrate.
- Certificate mutation policy and additional capability-specific operations.
- Drive lifecycle races, provider failure/cancellation matrices, and the
  Windows/Linux/macOS execution matrix.
- Provider-backed commands in WI-07 and their script/REPL conformance evidence.

Path checks are not a sandbox against an adversary concurrently replacing
filesystem components. Certificate mutation remains a structured unsupported
capability. No remaining work is counted as complete by this checkpoint.
