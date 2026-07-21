---
title: Lower predicate switch clauses to bytecode
label: wayfinder:task
status: open
assignee: codex
blocked_by:
  - Catch filtered script and runtime failures
---

## Question

Compile predicate-scriptblock switch clauses without tree fallback, including
scoped `$_` and `$PSItem`, truth conversion, closure access, nested switches,
output, labels, break/continue/return/throw, cancellation, exception regions,
and parity with exact, wildcard, and regex switch execution.
