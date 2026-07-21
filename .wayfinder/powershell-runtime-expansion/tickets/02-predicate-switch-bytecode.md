---
title: Lower predicate switch clauses to bytecode
label: wayfinder:task
status: closed
assignee: codex
blocked_by:
  - Catch filtered script and runtime failures
---

## Question

Compile predicate-scriptblock switch clauses without tree fallback, including
scoped `$_` and `$PSItem`, truth conversion, closure access, nested switches,
output, labels, break/continue/return/throw, cancellation, exception regions,
and parity with exact, wildcard, and regex switch execution.

## Resolution

Predicate clauses now lower to scoped bytecode regions and agree with the
fallback interpreter for output truth, local writes, nested automatic items,
control transfer, exceptions, and cancellation. Bare mutations are silent,
explicit parenthesized mutations produce output, and comma switch conditions
parse with guaranteed recovery. The integrated 301-test suite, 100,000-script
corpus, formatting, dependency audits, fresh publish, and all required
performance probes pass. Full evidence is recorded in
[`01-predicate-switch-bytecode.md`](../../../work-items/runtime-expansion/01-predicate-switch-bytecode.md#result).
