# Shared definition of done

Every runtime work item is complete only when all applicable sections below
are satisfied. A passing happy-path unit test is not sufficient evidence.

## Compatibility

- Observable behavior is derived from current official PowerShell
  documentation and same-machine `pwsh` probes.
- Success, error, warning, verbose, debug, information, and progress streams
  are preserved where the feature can emit them.
- Parameter binding covers names, aliases, prefixes, positions, parameter
  sets, defaults, validation, pipeline input, common parameters, and platform
  constraints as applicable.
- Terminating and non-terminating errors have structured records, stable error
  IDs/categories, correct catchability, and correct `$Error` behavior.
- Cancellation, early downstream termination, disposal, and `finally` cleanup
  are tested at every asynchronous or resource-owning boundary.
- Persistent REPL submissions observe the same state, redefinition, cleanup,
  and error behavior as script-file execution.
- Bytecode and tree-interpreter paths agree whenever fallback remains possible.

## Correctness tests

- Focused unit tests cover normal, empty, null, scalar, collection, nested,
  malformed, and failure cases.
- Integration tests exercise at least one complete script and one persistent
  REPL sequence.
- Concurrency features include deterministic race, cancellation, boundedness,
  and shutdown tests without timing-only assertions.
- Platform-specific behavior is guarded and tested on its supported platform;
  unsupported platforms produce a documented structured error.
- The deterministic corpus runs at the appropriate scale once integrated.
- The complete Release test suite passes with zero skipped tests unless a skip
  has a documented, platform-specific reason.

## Engineering quality

- Release build has zero warnings and zero errors. Warning suppressions and
  pragmas are not used as fixes.
- `dotnet format ... --verify-no-changes` passes.
- NuGet has no vulnerable or deprecated direct/transitive packages.
- npm has no vulnerabilities in production or development dependencies.
- Resource ownership is explicit. Enumerators, channels, processes, files,
  sockets, cancellation registrations, and runspaces are disposed on every
  exit path.
- Public APIs have stable names, nullability, and documentation.
- No feature leaves stale fallback claims, limitations, examples, or command
  catalog entries in `README.md`, `docs/`, or editor metadata.

## Performance evidence

- Benchmark a fresh Release publish, never an existing artifact.
- Use `editors/vscode/test-fixtures/large-demo.ps1` for the required process,
  parser, and complete-analysis comparisons.
- Report fixture path and bytes, PWR and `pwsh` median/P95 latency, median
  speedup, and sustained time/allocation per parse and analysis.
- Run the numeric runtime fixture and report the portable VM separately from
  the CLR-JIT tier and CPython comparison.
- Add a subsystem benchmark when the item introduces a new hot path: pipeline
  throughput/backpressure, module lookup, provider enumeration, command
  dispatch, serialization, or job/remoting fan-out.
- Compare runs only on the same machine and power state. State the workload;
  do not claim general superiority from a microbenchmark.

## Delivery

- The corresponding work item and Wayfinder ticket contain a concise result
  with test counts, audit results, benchmarks, and remaining limitations.
- Changes are committed intentionally with unrelated user work excluded.
- The worktree state is inspected after commit so uncommitted concurrent work
  is reported rather than accidentally included.
