# WI-04: Implement providers and drives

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
