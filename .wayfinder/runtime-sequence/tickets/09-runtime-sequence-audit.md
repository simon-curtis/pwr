---
title: Audit the completed runtime sequence
label: wayfinder:task
status: closed
assignee: codex
blocked_by:
  - Bind command parameters from pipeline input
  - Apply default values and validation attributes
  - Trampoline tail calls across REPL submissions
  - Lower try catch and finally to bytecode
---

## Question

Run the integrated compatibility matrix, eliminate stale fallback assumptions
and documentation, audit packages and diagnostics, execute all mandated fresh
Release benchmarks, and record precise final limitations and performance.

## Result

- The integrated cross-submission matrix covers conversion, aliases, mandatory
  parameters, parameter sets, property pipeline binding, defaults, validation,
  persisted functions, session tail calls, switch, and exception regions.
- The redirected CLI REPL accepted a multiline function definition and invoked
  it from the next submission, producing `42`.
- All 279 Release tests pass; formatting reports no changes; NuGet reports no
  vulnerable or deprecated direct/transitive packages; npm reports zero
  vulnerabilities.
- Fresh Release benchmark, `large-demo.ps1` (7,121 bytes): PWR process median
  161.57 ms / P95 191.27 ms; `pwsh` median 441.54 ms / P95 507.23 ms; median
  speedup 2.73x. Sustained parser: 0.125 ms and 96,980 B per parse. Complete
  analysis: 16.599 ms and 1,330,777 B per analysis.
- Numeric 10,000-iteration runtime fixture: portable bytecode VM median 0.363
  ms / P95 0.487 ms and 552 B per execution; CPython 3.13.13 median 0.464 ms /
  P95 0.785 ms, a 1.28x VM speedup. CLR-JIT median 0.007 ms / P95 0.012 ms and
  296 B per execution, a 63.60x speedup. These are workload-specific results.
- Documented limits remain predicate-switch fallback, exception filters,
  catchability of VM/runtime failures, incomplete native built-ins, and the
  explicitly out-of-scope PowerShell subsystems and asynchronous backpressure.
