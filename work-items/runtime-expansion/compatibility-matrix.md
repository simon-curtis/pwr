# Compatibility evidence matrix

Use this matrix for each subsystem. Add concrete fixture names and test links
to the work item's result when it closes.

| Dimension | Required evidence |
|---|---|
| Parsing | Valid forms, incomplete REPL forms, recovery after malformed input, UTF-8 spans |
| Semantics | Symbol ownership, scope, inferred/runtime types, command/member resolution |
| Binding | Positional/named arguments, aliases, prefixes, parameter sets, pipeline binding, common parameters |
| Execution | Bytecode path, fallback path where applicable, persistent compiled scripts |
| Output | Scalar/collection enumeration, success ordering, formatting boundary |
| Errors | Non-terminating versus statement/script terminating, error ID/category/target, `$Error` |
| Control flow | `return`, `break`, `continue`, `throw`, `exit`, nested `finally` |
| State | Script/local/private/module/global scope, REPL persistence, redefinition and cleanup |
| Cancellation | Before start, while blocked, between records, during cleanup, repeated reuse |
| Resources | Bounded queues/buffers, disposal, process/socket/file ownership, no orphaned work |
| Concurrency | Ordering, throttling, race-free completion, fan-out aggregation, deterministic tests |
| Security | Path traversal, module trust, secret handling, transport authentication, deserialization limits |
| Platform | Windows/Linux/macOS behavior and structured unsupported-platform results |
| Performance | Fresh publish, named fixture, median/P95, allocations, no diagnostic contamination |
| Documentation | User-visible syntax, exact support level, limitations, examples, catalog/hover alignment |

## Probe recording template

For every behavior inferred from `pwsh`, record:

```text
PowerShell version:
Operating system:
Probe source:
stdout:
stderr:
exit code:
structured properties inspected:
PWR test that locks the behavior:
```

Avoid asserting only display text when structured objects or error records are
the actual contract. Normalize platform paths and line endings only where
PowerShell itself is platform-dependent.
