---
title: Catch filtered script and runtime failures
label: wayfinder:task
status: closed
assignee: codex
---

## Question

Implement PowerShell-compatible catch filters and a terminating-error model that
allows eligible VM, command, conversion, and runtime failures to be caught while
preserving finally unwinds, rethrow identity, error records, cancellation
semantics, nested regions, fallback behavior, and persistent-session cleanup.

## Resolution

- Typed catches now match explicit throws plus eligible arithmetic, conversion,
  parameter-binding, member, host-command, and VM/runtime failures in both the
  bytecode VM and tree-interpreter fallback. Cancellation and critical CLR
  failures bypass catches while retaining `finally` unwinds.
- Catch-scoped `$_` and `$PSItem` expose a public structured
  `RuntimeErrorRecord`; bare rethrow preserves record and exception identity,
  and persistent `$Error` stores the newest 256 records.
- Runtime and binding failures are statement-terminating outside protected
  regions, whereas explicit `throw` and escalated command errors terminate the
  script. `Write-Error` remains non-terminating unless `-ErrorAction Stop` or
  `$ErrorActionPreference = 'Stop'` escalates it.
- Release validation passed with 288 tests and zero warnings. Formatting,
  NuGet vulnerable/deprecated audits, and npm audits are clean. A redirected
  multiline REPL catch persisted its error record into the next submission.
- Fresh `large-demo.ps1` (7,121 bytes) results: PWR process median 149.16 ms /
  P95 157.16 ms; `pwsh` median 407.03 ms / P95 506.47 ms; median speedup 2.73x.
  Sustained parser: 0.128 ms and 96,982 B per parse. Complete analysis: 9.137 ms
  and 1,335,833 B per analysis.
- Fresh numeric 10,000-iteration runtime fixture: portable VM median 0.342 ms /
  P95 0.548 ms and 560 B per execution; CPython 3.13.13 median 0.465 ms / P95
  0.828 ms, a 1.36x speedup. CLR-JIT median 0.009 ms / P95 0.013 ms and 304 B,
  a 54.65x speedup. These results are workload-specific.
