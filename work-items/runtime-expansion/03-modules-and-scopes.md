# WI-03: Implement modules and scope isolation

## Outcome

PWR loads script and manifest modules into isolated session states, exports only
declared members, resolves qualified and autoloaded commands deterministically,
and preserves PowerShell scope behavior across scripts, functions, modules, and
REPL submissions.

## Runtime model

- Replace the flat session variable/function dictionaries with a scope chain:
  global, script, module, local, and private visibility plus explicit scope
  qualifiers.
- Represent a module with identity, name, semantic version, GUID when present,
  root path, manifest, root module, nested modules, required modules, exports,
  private members, initialization state, and load diagnostics.
- Discover modules from ordered `PSModulePath` entries with case/platform path
  rules, version-folder selection, and canonical-path deduplication.
- Parse `.psd1` manifests as constrained data, never arbitrary unrestricted
  script execution. Validate root/nested/required modules and export filters.
- Execute `.psm1` in a module scope. Implement `Export-ModuleMember`,
  `Import-Module`, `Get-Module`, and `Remove-Module` as the bootstrap command set.
- Support `ModuleName\CommandName`, aliases, prefixes, `-NoClobber`, `-Force`,
  `-Scope`, selective exports, and `-PassThru`.
- Implement command autoloading with `$PSModuleAutoLoadingPreference`, negative
  lookup caching, cache invalidation, and cycle-safe concurrent imports.
- Preserve module state between REPL submissions; removal invalidates exported
  resolution without corrupting already-running frames.
- Define binary-module policy explicitly. Loading arbitrary PowerShell cmdlet
  assemblies requires a stable PWR adapter contract and must not pretend that
  PowerShell internal API binary compatibility exists.

## Required tests

- Name/path/manifest imports, multiple versions, required and nested modules,
  explicit exports, wildcard exports, private members, aliases, and variables.
- Duplicate/cyclic dependency graphs, partial initialization failure, retry,
  force reload, remove/reimport, and cache invalidation.
- Local versus global import from scripts, functions, modules, and REPL.
- Command shadowing and qualified lookup with two modules exporting the same name.
- Concurrent autoload of one module executes initialization exactly once.
- Symlink/path traversal and untrusted manifest values cannot escape the module
  root or trigger arbitrary host execution.
- Platform path/casing fixtures on Windows and Unix.

## Exit criteria

- Module scope and command resolution are public runtime services used by the
  binder, VM, interpreter, command ledger, jobs, and remoting.
- Every loaded module can be enumerated with consistent metadata and cleanly
  removed where PowerShell permits removal.
- Persistent REPL import, use, reload, and removal sequences match probes.

## Primary references

- [about_Modules](https://learn.microsoft.com/en-us/powershell/module/microsoft.powershell.core/about/about_modules?view=powershell-7.5)
- [about_Module_Manifests](https://learn.microsoft.com/en-us/powershell/module/microsoft.powershell.core/about/about_module_manifests?view=powershell-7.6)
- [Import-Module](https://learn.microsoft.com/en-us/powershell/module/microsoft.powershell.core/import-module?view=powershell-7.6)

## Result

Completed 2026-07-21. `EvaluationSession` now owns explicit global, script,
module, and local scope services plus persistent module discovery and lifecycle
APIs. Script modules execute in isolated owning scopes; exported functions keep
direct references to those scopes across REPL submissions, while private state
never enters ordinary caller resolution. Explicit `global:`, `script:`,
`local:`, and `private:` variable access shares one implementation between
bytecode and interpreter fallback.

The constrained manifest reader accepts literal arrays and nested module
specifications without executing PowerShell. Root, nested, and required module
paths are checked component-by-component after link resolution. Discovery uses
ordered `PSModulePath` roots, host filesystem casing, semantic-version folders,
exact/minimum/maximum constraints, and canonical identities. Required and
nested modules, wildcard filters, aliases, exported variables, prefixes,
no-clobber, local/global scope, pass-through metadata, force reload, removal,
retry after failure, and qualified lookup are covered. Arbitrary binary module
assemblies are rejected until a public PWR adapter contract exists.

Autoloading implements `All`, `ModuleQualified`, and `None`, with a shared lazy
export catalog, session negative cache, and invalidation on import, removal,
reload, or path changes. Per-identity gates initialize one canonical module
once, while async-local dependency chains distinguish a real cycle from
concurrent callers. Removal invalidates future resolution without invalidating
the direct scope/program references held by an active frame. Module services
and bootstrap commands are lazy, retaining the allocation-light ordinary
session path.

PowerShell 7.6 probes confirmed module-private members are hidden, script state
persists (`Get-Counter` returned 41 from an initial value of 40), external
removal removes future command resolution, and `-Scope Local` makes a command
visible inside a function but not after it returns. The implementation follows
the current [about_Scopes](https://learn.microsoft.com/en-us/powershell/module/microsoft.powershell.core/about/about_scopes?view=powershell-7.6),
[about_Module_Manifests](https://learn.microsoft.com/en-us/powershell/module/microsoft.powershell.core/about/about_module_manifests?view=powershell-7.6),
[Import-Module](https://learn.microsoft.com/en-us/powershell/module/microsoft.powershell.core/import-module?view=powershell-7.6),
and [about_Preference_Variables](https://learn.microsoft.com/en-us/powershell/module/microsoft.powershell.core/about/about_preference_variables?view=powershell-7.6)
contracts.

Release validation passed 261 language tests, 66 language-server tests, and
100,000 generated parser/runtime programs in 4.9 seconds, with zero warnings or
errors and clean NuGet/npm vulnerability and deprecation audits. On the
7,121-byte `large-demo.ps1` fixture, a fresh Release publish parsed in 144.16 ms
median / 209.60 ms P95 versus `pwsh` at 405.28 ms / 475.36 ms, a 2.81x median
speedup. Sustained parsing measured 0.121 ms and 96,981 allocated bytes per
parse; complete document analysis measured 16.043 ms and 1,338,453 bytes per
analysis. The numeric runtime retained 400 bytes per CLR-JIT execution and 656
bytes per bytecode-VM execution.
