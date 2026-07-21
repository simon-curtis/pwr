# WI-07: Implement provider-backed command families

## Outcome

PowerShell navigation and item commands operate uniformly across every provider
capability while retaining provider-specific dynamic parameters and errors.

## Command families

- Location/drive: `Get-Location`, `Set-Location`, `Push-Location`,
  `Pop-Location`, `Get-PSDrive`, `New-PSDrive`, `Remove-PSDrive`.
- Discovery: `Resolve-Path`, `Convert-Path`, `Test-Path`, `Split-Path`,
  `Join-Path`.
- Item/container: `Get/New/Set/Clear/Copy/Move/Rename/Remove-Item`,
  `Get-ChildItem`.
- Content: `Get/Set/Add/Clear-Content` with streaming readers/writers, encoding,
  delimiters, raw/tail/wait behavior, and cancellation.
- Properties: `Get/Set/Clear/Copy/Move/New/Remove/Rename-ItemProperty`.
- Provider/drive discovery and capability inspection.

## Shared behavior

- Bind `-Path` from pipeline by value/property and support `-LiteralPath` as a
  distinct parameter set that never expands wildcards.
- Preserve source order across multiple paths and emit non-terminating errors
  per failing path while continuing eligible inputs.
- Implement include/exclude/filter/depth/recurse/force semantics at the correct
  layer. Provider-native filters are not emulated as post-filtering when that
  would change traversal or errors.
- Apply `ShouldProcess` before every mutation and aggregate `Confirm` decisions
  according to host responses.
- Stream recursive traversal and content where possible; operations that buffer
  must state and enforce bounds.
- Define overwrite, container merge, pass-thru, link, and cross-provider
  copy/move behavior from probes.

## Required tests

- Every family across FileSystem, Environment, Variable, Function, and Alias
  providers; platform-specific Registry/Certificate matrices.
- Wildcard versus literal paths, multiple matches, no matches, provider-qualified
  paths, relative paths, and paths received from pipeline properties.
- Recursive cycles through links, deep trees, access errors, concurrent mutation,
  cancellation, and early downstream termination.
- Content encodings, BOM behavior, line endings, empty/final lines, large files,
  tail/wait cancellation, and exclusive/shared access.
- WhatIf makes no state change; Confirm decisions are deterministic in tests.
- Cross-drive and cross-provider operations match supported PowerShell behavior
  or return a precise capability error.

## Exit criteria

- Commands contain no provider-specific `if filesystem` branches outside
  adapters/capability negotiation.
- Destructive commands have traversal, symlink, wildcard, and confirmation
  security tests.
- Provider state remains isolated across runspaces and correct across REPL use.
