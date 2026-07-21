# PowerShell runtime expansion work items

This folder is the execution-level backlog for completing the PWR runtime.
It expands the higher-level Wayfinder map in
[`../../.wayfinder/powershell-runtime-expansion/map.md`](../../.wayfinder/powershell-runtime-expansion/map.md)
into independently reviewable engineering deliverables.

The target is observable PowerShell compatibility, not binary compatibility
with PowerShell's internal CLR types. Every item must preserve PWR's persistent
REPL, separate success and error streams, cancellation, bounded resource use,
raw native-process arguments, and measured performance advantage.

## Current baseline

- Exception filters and catchable runtime failures are complete in commit
  `5b17e2d`.
- Predicate-switch bytecode has an in-progress checkpoint in commit `958aa84`.
  Its Wayfinder ticket remains open because the full compatibility matrix,
  documentation, benchmarks, and closing commit are not complete.
- The language runtime currently has only three built-in commands implemented
  directly: `Write-Output`, `Write-Error`, and `Out-String`.
- The language server has a generated built-in command catalog, but that
  catalog is not yet an executable runtime registry.
- Pipelines are lazy and synchronous. Native stdin/stdout is concurrent, but
  managed and native stages use bounded asynchronous backpressure while wholly
  synchronous managed pipelines retain direct pull execution.
- Modules, providers, runtime classes, runspaces/jobs, remoting, and workflows
  do not yet have runtime implementations.
- A concurrent `tests/Pwr.Corpus` project is present locally. It should become
  a required deterministic stress gate once its owning change is integrated;
  this folder does not modify or claim ownership of it.

## Dependency route

```text
WI-01 Predicate switch ───────────────────────────────────────────┐
WI-02 Async pipelines ───────┬──────────────┬─────────────────────┤
WI-03 Modules/scopes ────────┼─────┬────────┼──────────────┐      │
                             │     │        │              │      │
                             │  WI-04    WI-08          WI-09    │
                             │ Providers  Classes        Jobs     │
                             │     │        │              │      │
                             └── WI-05 Command ledger ─────┤      │
                                   │                       │      │
                              WI-06 Core commands       WI-10    │
                              WI-07 Provider commands   Remoting  │
                                                           │      │
                                                     WI-11 Workflow
                                                                  │
WI-12 REPL/host compatibility and WI-13 quality gates apply to all│
                                                                  v
                                                        WI-14 Final audit
```

## Work item index

| ID | Work item | State | Primary dependencies |
|---|---|---|---|
| WI-01 | [Finish native predicate-switch bytecode](01-predicate-switch-bytecode.md) | Complete | Exception runtime |
| WI-02 | [Add bounded asynchronous pipelines](02-bounded-async-pipelines.md) | Complete | Exception runtime |
| WI-03 | [Implement modules and scope isolation](03-modules-and-scopes.md) | Complete | Exception runtime |
| WI-04 | [Implement providers and drives](04-providers-and-drives.md) | Blocked | WI-03 |
| WI-05 | [Create the executable command compatibility ledger](05-command-compatibility-ledger.md) | Blocked | WI-03, WI-04 |
| WI-06 | [Implement core object and stream commands](06-core-command-families.md) | Blocked | WI-02, WI-05 |
| WI-07 | [Implement provider-backed commands](07-provider-command-families.md) | Blocked | WI-02, WI-04, WI-05 |
| WI-08 | [Implement runtime classes and enums](08-classes-and-enums.md) | Blocked | WI-03 |
| WI-09 | [Implement runspaces and jobs](09-runspaces-and-jobs.md) | Blocked | WI-02, WI-03, WI-05 |
| WI-10 | [Implement remoting](10-remoting.md) | Blocked | WI-05, WI-09 |
| WI-11 | [Implement durable workflows](11-workflows.md) | Blocked | WI-08, WI-09, WI-10 |
| WI-12 | [Preserve REPL and host compatibility](12-repl-and-host-compatibility.md) | Continuous | Every runtime item |
| WI-13 | [Enforce quality, security, and performance gates](13-quality-security-performance.md) | Continuous | Every runtime item |
| WI-14 | [Audit the completed expansion](14-final-runtime-audit.md) | Blocked | WI-01 through WI-13 |

## How to use these files

1. Work dependency-ready items only. Claim the corresponding Wayfinder ticket
   before editing runtime code.
2. Establish behavior with current Microsoft documentation and same-machine,
   diagnostic-free `pwsh` probes.
3. Implement the smallest coherent compatibility family, not isolated command
   names with inconsistent semantics.
4. Add unit, integration, REPL, cancellation, failure, and resource-bound tests
   listed in the item.
5. Apply the shared [definition of done](definition-of-done.md).
6. Record exact limitations and measured workloads; never turn a narrow
   benchmark into a broad performance claim.

The [compatibility matrix](compatibility-matrix.md) defines the evidence format
used across work items. The
[command-surface completion target](command-surface-target.md) defines the
measurable meaning of a complete runtime command catalog.
