# WI-06: Implement core object and stream command families

## Outcome

PWR provides a substantially complete native command surface for everyday
object and stream processing, built from shared semantics rather than isolated
one-off handlers.

This item owns Tier 1 and the applicable Tier 2 families defined in the
[command-surface completion target](command-surface-target.md).

## Shared command runtime first

- Implement all common parameters and preference overrides: error, warning,
  verbose, debug, information, progress, output/error variables, pipeline
  variable, buffering, WhatIf, and Confirm where applicable.
- Expand command results from success/error strings into typed stream records
  with origin, invocation, sequence, and structured error data.
- Add a command invocation context with `ShouldProcess`, `ShouldContinue`, host
  interaction policy, paging/formatting hints, and cancellation.
- Support begin/process/end/clean lifecycle for advanced functions and native
  built-ins over the bounded pipeline engine.
- Define wildcard, property-expression, scriptblock, comparison, culture,
  case-sensitivity, and stable-sort helpers once and share them.

## Implementation families

1. **Object filtering and projection**: `Where-Object`, `ForEach-Object`,
   `Select-Object`, `Select-String`, `Get-Member`, `Add-Member`.
2. **Ordering and aggregation**: `Sort-Object`, `Group-Object`, `Measure-Object`,
   `Compare-Object`, `Tee-Object`.
3. **Stream and output**: `Write-Output`, `Write-Error`, `Write-Warning`,
   `Write-Verbose`, `Write-Debug`, `Write-Information`, `Write-Progress`,
   `Out-String`, `Out-Null`, `Out-Default`, host output commands.
4. **Formatting**: `Format-Table`, `Format-List`, `Format-Wide`, `Format-Custom`
   plus formatting records/views that remain distinct from ordinary objects.
5. **Variables/functions/aliases**: get/set/new/remove/clear/test operations with
   scope, visibility, option, module, and provider integration.
6. **Invocation and expression**: `Invoke-Expression`, call/dot sourcing,
   `Invoke-Command` local mode, `New-Object`, type conversion, command discovery,
   history-independent utility operations.
7. **Utility primitives**: date/time, random, sleep, JSON/CSV/string conversion,
   hashing, GUIDs, culture, and version operations prioritized by the ledger.

## Safety decisions

- Formatting never mutates or stringifies objects before the final host boundary.
- `Invoke-Expression` executes in a documented scope and never bypasses parser,
  language mode, cancellation, or module policy.
- JSON/XML/deserialization commands enforce depth, size, and type-instantiation
  limits and never enable unsafe polymorphic deserialization by default.
- `Start-Process` and native invocation preserve raw argv and explicit process
  ownership; shell interpolation is never silently introduced.

## Required tests

- Per-family PowerShell probe tables covering parameter sets, null/scalar/array,
  property expressions, scriptblocks, pipeline binding, common parameters, and
  all emitted streams.
- Stable ordering and bounded-memory tests for sort/group/measure; document any
  operation that necessarily buffers the complete input.
- Formatting tests inspect formatting records and final CLI text separately.
- WhatIf/Confirm tests use a deterministic fake host; noninteractive mode must
  never hang waiting for input.
- Persistent REPL tests for variables, aliases, functions, preferences, and
  redefinition.

## Exit criteria

- Every ledger entry in the selected core families is native or explicitly
  documented with a narrow unsupported reason.
- No editor-visible command silently routes to unresolved runtime behavior.
- Required shared definition-of-done and pipeline performance gates pass.

## Primary reference

- [about_CommonParameters](https://learn.microsoft.com/en-us/powershell/module/microsoft.powershell.core/about/about_commonparameters?view=powershell-7.6)
