---
title: Resolve PowerShell parameter sets
label: wayfinder:task
status: closed
assignee: codex
blocked_by:
  - Enforce mandatory parameters and parameter aliases
---

## Question

Represent parameter-set membership and defaults, eliminate incompatible sets as
arguments bind, select one valid set, and diagnose ambiguity or no-match before
handler/function execution.

## Resolution

Function and registered-command parameters now carry case-insensitive
parameter-set membership plus set-specific mandatory metadata. Binding
intersects memberships as arguments arrive, gives a compatible default set
precedence, uses mandatory satisfaction when no default resolves the call, and
reports ambiguity or no-match before execution. Parameters without explicit
membership remain common to all sets, and an undeclared default name defines a
valid fallback set as it does in `pwsh`.

The selected metadata persists through later REPL submissions and is enforced
at semantic/bound call sites, bytecode entry, allocation-free alternating-set
tail rebinding, interpreter fallback, and registered-command conversion.
Handlers receive the selected name through `CommandContext.ParameterSetName`.
`[CmdletBinding()]` metadata statements now lower as bytecode no-ops rather than
forcing interpreter fallback.

Release validation completed with 0 warnings, 0 errors, and 220 passing tests;
changed C# files passed the formatting verifier, and the transitive
vulnerability audit found no vulnerable packages. A fresh Release publish was
benchmarked with the diagnostic-free 7,121-byte
`editors/vscode/test-fixtures/large-demo.ps1` fixture: `pwr` startup plus parsing
measured 138.63 ms median / 183.07 ms P95 versus `pwsh` at 406.17 ms /
451.97 ms, a 2.93x median speedup. Sustained parsing measured 0.109 ms and
96,980 allocated bytes per parse; complete document analysis measured
10.561 ms and 1,325,659 allocated bytes per analysis. On the numeric
10,000-iteration runtime fixture, the bytecode VM measured 0.322 ms median /
0.431 ms P95 and 616 bytes per execution versus CPython 3.13.13 at 0.403 ms /
0.781 ms, a 1.25x median speedup; the CLR-JIT tier measured 0.006 ms /
0.012 ms and 296 bytes, a 66.05x median speedup over that CPython fixture.
