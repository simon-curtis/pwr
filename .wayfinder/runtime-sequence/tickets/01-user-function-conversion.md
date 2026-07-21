---
title: Convert typed user-function arguments
label: wayfinder:task
status: closed
assignee: codex
blocked_by: []
---

## Question

Implement PowerShell-compatible typed argument conversion for user functions
across ordinary bytecode calls, interpreter fallback, direct and mutual tail
rebinding, arrays, enums, null/default values, and binding failures without
regressing frame isolation or persistent-session functions.

## Resolution

Typed user-function arguments now use the shared PowerShell value converter in
ordinary bytecode frames, tree-interpreter frames, direct and mutual tail-frame
rebinding, and functions invoked from later evaluation-session submissions.
Conversion covers invariant scalars, Boolean truthiness, arrays with element
conversion, case-insensitive enums, null/default value-type behaviour, nullable
nulls, and public single-string constructors. A failed conversion writes a
function binding error and returns without executing the body. Exact-type
numeric and Boolean tail arguments retain an unboxed allocation-free path.

Evidence: 199 Release tests passed with zero warnings/errors; dependency audit
found no vulnerable direct or transitive packages. On the required 7,121-byte
fixture PWR startup plus parsing was 138.70 ms median / 192.40 ms P95 versus
`pwsh` 413.31 / 502.86 ms (2.98x median); sustained parsing was 0.110 ms and
96,980 B per parse; complete analysis was 10.691 ms and 1,292,376 B per
analysis. The numeric no-codegen VM was 0.318 ms median / 0.479 ms P95 versus
CPython 0.419 / 0.501 ms (1.32x), while the separate CLR-JIT tier was 0.006 /
0.017 ms (67.61x median).
