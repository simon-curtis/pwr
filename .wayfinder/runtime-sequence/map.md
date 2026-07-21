---
title: Complete the PowerShell-compatible runtime sequence
label: wayfinder:map
status: closed
---

## Destination

Implement the complete agreed runtime sequence with PowerShell-compatible
observable behaviour across bytecode, interpreter fallback, persistent REPL
sessions, and host commands, while retaining the repository's correctness,
security, documentation, and performance gates.

## Notes

- This map explicitly carries execution through the map; its tickets produce
  implementation commits, not planning-only decisions.
- Work tickets in dependency order, one ticket per goal session.
- Every ticket includes tests for bytecode and fallback paths where applicable,
  current public/design documentation, zero-warning Release validation, the
  vulnerability audit, fresh-publish required benchmarks, and an intentional
  commit.
- Preserve raw native-process argv and existing lazy pipeline behaviour.
- Do not claim broad PowerShell or Python performance from a narrow fixture;
  report each measured engine and workload precisely.

## Decisions so far

<!-- Closed ticket links and one-line resolution gists are appended here. -->

- [Convert typed user-function arguments](tickets/01-user-function-conversion.md) — Shared runtime conversion now covers bytecode, interpreter, tail-rebinding, and persisted-function calls with non-executing binding failures.
- [Enforce mandatory parameters and parameter aliases](tickets/02-mandatory-aliases.md) — Canonical and alias binding plus mandatory enforcement now agree across semantic analysis, bytecode, fallback interpretation, tail calls, persisted functions, and host commands.
- [Resolve PowerShell parameter sets](tickets/03-parameter-sets.md) — Default precedence, membership intersection, set-specific mandatory checks, and ambiguity/no-match behavior now agree across functions, REPL persistence, tail rebinding, fallback, and host commands.
- [Bind command parameters from pipeline input](tickets/04-pipeline-binding.md) — Four-phase by-value/property binding now runs lazily per record with conversion, aliases, parameter sets, cancellation, and separate errors across functions and host commands.
- [Apply default values and validation attributes](tickets/05-defaults-validation.md) — Ordered defaults and seven declarative validations now share conversion-first binding across bytecode, fallback, tail calls, persisted functions, pipelines, and host commands.
- [Trampoline tail calls across REPL submissions](tickets/06-cross-submission-tail-calls.md) — Session-resolved tail calls now reuse one VM loop across programs while honoring redefinitions, shared globals, current binding metadata, cancellation, and bounded frame growth.
- [Lower switch statements to bytecode](tickets/07-switch-bytecode.md) — Collection-aware exact, wildcard, and regex switches now lower with multi-match and per-item default behavior, scoped automatic items, labels, break/continue, cancellation, and predicate fallback.
- [Lower try catch and finally to bytecode](tickets/08-exception-bytecode.md) — Static exception regions and one VM transfer path now implement typed catch, rethrow, nested finally unwinds, return and loop control, cancellation cleanup, error output, and matching fallback catch behavior.
- [Audit the completed runtime sequence](tickets/09-runtime-sequence-audit.md) — The integrated REPL/runtime matrix, 279 tests, formatting, dependency audits, fresh publish, and all mandated performance gates pass with precise limitations documented.

## Remaining limitations

- Exception filters are not implemented. Runtime and cancellation exceptions
  run `finally` but bypass typed script catches.

## Out of scope

- Modules, providers, remoting, jobs, workflows, classes, and the complete
  built-in command catalog are outside this runtime sequence.
- Asynchronous bounded pipeline backpressure remains a separate compatibility
  effort.
