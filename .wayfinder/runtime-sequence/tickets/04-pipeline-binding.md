---
title: Bind command parameters from pipeline input
label: wayfinder:task
status: closed
assignee: codex
blocked_by:
  - Resolve PowerShell parameter sets
---

## Question

Implement `ValueFromPipeline` and `ValueFromPipelineByPropertyName` binding with
conversion, aliases, parameter-set selection, lazy upstream enumeration,
per-record handler invocation semantics, cancellation, and separate error
output.

## Resolution

Common and set-specific `ValueFromPipeline` and
`ValueFromPipelineByPropertyName` metadata now flows through semantic symbols,
bytecode, persisted functions, interpreter metadata, and registered-command
descriptors. Downstream calls defer pipeline-satisfiable mandatory and
ambiguity decisions until a record is available. The shared runtime binder then
applies PowerShell's exact-value, exact-property, converted-value, and
converted-property phases; canonical names and aliases match dictionary,
component-model, and public CLR properties case-insensitively. Explicit
arguments win, exact/set-specific bindings narrow candidate parameter sets,
and every record reruns conversion, set selection, and mandatory validation.

Opted-in functions and handlers execute once per upstream record. Empty input
executes neither, conversion failures skip only their record, and handler plus
binding errors remain separate from success output. Bytecode, interpreter
fallback, and persisted REPL functions share the behavior. Lazy iterators
preserve downstream early-stop disposal and check cancellation between records;
registered commands without pipeline metadata retain their existing single-call
lazy-stream contract, and native argv remains untouched.

Release validation completed with 0 warnings, 0 errors, and 235 passing tests;
changed C# files passed the formatting verifier, and the transitive
vulnerability audit found no vulnerable packages. A fresh Release publish was
benchmarked with the diagnostic-free 7,121-byte
`editors/vscode/test-fixtures/large-demo.ps1` fixture: `pwr` startup plus parsing
measured 150.60 ms median / 170.02 ms P95 versus `pwsh` at 402.01 ms /
437.35 ms, a 2.67x median speedup. Sustained parsing measured 0.122 ms and
96,982 allocated bytes per parse; complete document analysis measured
10.895 ms and 1,326,354 allocated bytes per analysis. On the numeric
10,000-iteration runtime fixture, the bytecode VM measured 0.334 ms median /
0.372 ms P95 and 616 bytes per execution versus CPython 3.13.13 at 0.440 ms /
0.570 ms, a 1.32x median speedup; the CLR-JIT tier measured 0.006 ms /
0.008 ms and 296 bytes, a 73.32x median speedup over that CPython fixture.
These runtime figures describe the numeric loop, not pipeline-heavy workloads.
