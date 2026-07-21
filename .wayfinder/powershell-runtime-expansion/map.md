---
title: Complete the PowerShell runtime expansion
label: wayfinder:map
status: open
---

## Destination

Expand PWR from its current language core into a PowerShell-compatible runtime
covering exception filters and runtime-error catches, predicate switches,
asynchronous bounded pipelines, the built-in command surface, modules,
providers, classes, jobs, remoting, and workflows, while preserving the REPL,
performance, correctness, security, and documentation gates.

## Notes

- This map carries implementation through the map: tickets produce tested,
  documented milestone commits rather than planning-only decisions.
- Work tickets in dependency order, one ticket per goal session.
- Use current official Microsoft PowerShell documentation and same-machine
  `pwsh` probes to establish observable compatibility before implementation.
- Every implementation ticket requires zero-warning Release validation, zero
  failing tests, current docs, secure maintained dependencies, and an
  intentional commit. Runtime-impacting milestones also run the repository's
  fresh-publish benchmark gates.
- Preserve persistent-session behavior, success/error stream separation,
  cancellation, lazy enumeration, raw native argv, and bounded resource use.
- Do not claim general performance from narrow fixtures; name the workload and
  execution engine for every result.

## Decisions so far

<!-- Closed ticket links and one-line resolution gists are appended here. -->

- [Catch filtered script and runtime failures](tickets/01-exception-filters-runtime-errors.md) — Typed catches, structured error records, statement termination, command-error escalation, rethrow identity, cancellation exclusions, and persistent-session behavior now agree across bytecode and fallback execution.
- [Lower predicate switch clauses to bytecode](tickets/02-predicate-switch-bytecode.md) — Scoped predicate regions, PowerShell truth/output behavior, control-flow cleanup, interpreter parity, and comma-condition parser recovery now pass the full quality and performance gates.
- [Add bounded asynchronous pipelines](tickets/03-bounded-async-pipelines.md) — Bounded managed/native execution plans now preserve ordering and stream identity, propagate failures after prior output, cancel blocked stages and process trees deterministically, and retain the synchronous direct-pull fast path.
- [Implement modules and scope isolation](tickets/04-module-scope-runtime.md) — Constrained manifests, isolated persistent module scopes, versioned discovery, dependency-safe initialization, selective publication, qualified/autoloaded resolution, and deterministic reload/removal now share public session services across bytecode and fallback execution.

## Not yet specified

- The exact built-in command inventory will be partitioned after the command
  compatibility ledger identifies shared semantic families and subsystem
  dependencies.
- Provider-specific transactions, navigation edge cases, and dynamic
  parameters will graduate after the provider contract is implemented.
- Cross-process job persistence and remoting authentication transports will be
  ticketed after the common runspace and serialization boundaries exist.
- Workflow persistence, checkpointing, and recovery details depend on the job
  and remoting execution model.

## Out of scope

- Binary compatibility with PowerShell's internal CLR implementation types is
  not required; observable script, stream, protocol, and host behavior is.
- Reproducing historical security vulnerabilities or platform behavior no
  longer supported by current PowerShell is explicitly excluded.
