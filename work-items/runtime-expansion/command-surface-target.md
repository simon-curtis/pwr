# Command-surface completion target

This document turns "substantially complete PowerShell command surface" into
an auditable runtime target. Catalog presence, parser recognition, and language
server completion do not count as execution support.

## Catalog baseline

`src/Pwr.LanguageServer/BuiltInCommands.json` currently contains 526 entries:

| Kind | Entries |
|---|---:|
| Cmdlet | 325 |
| Function | 40 |
| Alias | 161 |

The 365 canonical cmdlet/function entries are distributed as follows:

| Module | Canonical entries |
|---|---:|
| Microsoft.PowerShell.Utility | 118 |
| Microsoft.PowerShell.Management | 61 |
| Microsoft.PowerShell.Core | 60 |
| PowerShellGet | 26 |
| Microsoft.PowerShell.PSResourceGet | 19 |
| Microsoft.PowerShell.Security | 15 |
| CimCmdlets | 14 |
| Microsoft.WSMan.Management | 13 |
| PackageManagement | 13 |
| PSDiagnostics | 10 |
| PSReadLine | 6 |
| Microsoft.PowerShell.Diagnostics | 5 |
| Microsoft.PowerShell.Archive | 2 |
| Microsoft.PowerShell.Host | 2 |
| Microsoft.PowerShell.ThreadJob | 1 |

Regenerate these figures from the catalog when it changes. The executable
ledger in WI-05 is the eventual source of truth; this snapshot only defines
the starting scope.

## Required classification

Every catalog entry must have exactly one ledger record with:

- canonical name, aliases, module, command kind, and implementation owner;
- one execution route: `native`, `module`, `provider`, `adapter`, or
  `capability-gated`;
- implementation and test status;
- supported platforms and required operating-system capabilities;
- stream, common-parameter, cancellation, and side-effect expectations;
- a compatibility evidence link and any deliberate deviation from `pwsh`.

No command may remain silently unresolved. A command that depends on an
unavailable service or platform feature must still resolve, inspect its
capability, and return a stable structured error explaining the missing
capability.

## Delivery tiers

The tiers establish build order, not permission to omit later tiers.

### Tier 0: shared invocation substrate

Implement parameter binding, aliases, pipeline input, output enumeration,
common parameters, ShouldProcess/WhatIf/Confirm, wildcard behavior, stream
routing, cancellation, help metadata, and structured errors. No command family
is complete while it bypasses this substrate.

### Tier 1: everyday language and object work

Cover discovery and help; object filtering, projection, grouping, sorting, and
measurement; variables, aliases, functions, history, formatting, output,
serialization, text/data conversion, diagnostics, and archive commands.
WI-06 owns these families.

### Tier 2: environment and extensibility

Cover module loading, scopes, filesystem/environment/alias/function/variable
providers, item/property/content commands, locations and drives, processes,
services where available, package/resource discovery, and security operations.
WI-03, WI-04, WI-06, and WI-07 own these families.

### Tier 3: concurrency and distributed execution

Cover jobs, thread jobs, runspaces, remoting/session commands, CIM/WSMan
adapters, host interaction, PSReadLine-equivalent REPL behavior, and the
explicit extended workflow mode. WI-09 through WI-12 own these families.

## Completion measures

The command surface is complete only when all of the following are true:

1. One hundred percent of catalog entries are classified and resolve through
   the runtime registry; editor-only metadata is rejected by an automated
   consistency test.
2. One hundred percent of aliases resolve to a classified canonical command
   and preserve the canonical command's binding and error behavior.
3. Every Tier 1 and Tier 2 canonical command has an executable native, module,
   provider, or adapter route with compatibility tests.
4. Every Tier 3 command has either an executable route or an explicit
   capability-gated route tested on both available and unavailable paths.
5. The generated ledger report contains zero `unclassified`, `unresolved`,
   `untested`, or undocumented-deviation records.
6. Representative commands from every family pass script, pipeline, and
   persistent-REPL matrices against the supported `pwsh` baseline.
7. All shared quality, security, resource-bound, and fresh performance gates
   in WI-13 pass with zero warnings and zero failing tests.

Counts alone cannot satisfy these measures. A placeholder handler, generic
"not implemented" exception, or external shell delegation is not an
implementation route unless the command is deliberately specified as a
capability adapter and its semantics are tested.

## Change control

When the catalog gains or loses commands, the same change must update the
ledger, generated completion report, compatibility tests, and this baseline.
A catalog change that creates an unclassified entry fails CI.
