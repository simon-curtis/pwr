---
title: Enforce mandatory parameters and parameter aliases
label: wayfinder:task
status: closed
assignee: codex
blocked_by:
  - Convert typed user-function arguments
---

## Question

Extend function and registered-command metadata and binding so mandatory
parameters and case-insensitive aliases participate in exact/prefix lookup,
duplicate detection, diagnostics, runtime binding, and documentation.

## Resolution

Function parameters and registered-command parameters now retain
case-insensitive aliases and mandatory metadata. Semantic binding gives exact
names precedence over unique prefixes, reports alias conflicts and ambiguous
prefixes, and diagnoses missing mandatory arguments. The bytecode VM,
interpreter fallback, tail-call rebinding, persisted REPL functions, and host
command conversion all enforce the same metadata before execution.

Release validation completed with 0 warnings, 0 errors, and 209 passing tests.
The transitive vulnerability audit reported no vulnerable packages. A fresh
Release publish was benchmarked with the diagnostic-free 7,121-byte
`editors/vscode/test-fixtures/large-demo.ps1` fixture: `pwr` process startup
plus parsing measured 162.53 ms median / 213.07 ms P95 versus `pwsh` at
444.21 ms / 507.54 ms, a 2.73x median speedup. Sustained parsing measured
0.137 ms and 96,981 allocated bytes per parse; complete document analysis
measured 11.472 ms and 1,318,403 allocated bytes per analysis. On the numeric
10,000-iteration runtime fixture, the bytecode VM measured 0.315 ms median /
0.493 ms P95 and 616 bytes per execution versus CPython 3.13.13 at 0.418 ms /
0.541 ms, a 1.33x median speedup; the CLR-JIT tier measured 0.007 ms /
0.011 ms and 296 bytes, a 61.54x median speedup over that CPython fixture.
