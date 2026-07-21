# WI-01: Finish native predicate-switch bytecode

## Outcome

Every predicate scriptblock clause in `switch` lowers to bytecode and behaves
like PowerShell without using the tree interpreter merely because a predicate
is present.

## Current state and gaps

Commit `958aa84` introduced predicate bytecode regions, captured predicate
output, child-variable restoration, shared truth conversion, interpreter
parity work, and ordinary-parenthesis comma parsing. The checkpoint passes the
existing tests, but this item is still open because the complete edge matrix
has not been locked down. In particular, bare mutation expressions can leak a
value into predicate truth, nested output/control interactions need stronger
coverage, and the parser-progress fix needs dedicated regression tests.

## Detailed tasks

- Define predicate-region bytecode metadata and verify nested-region stack
  cleanup on normal completion, `return`, switch `break`/`continue`, exceptions,
  cancellation, and statement-terminating errors.
- Preserve closure reads while making predicate-local writes disappear after
  each predicate invocation, including writes to `$_`/`$PSItem`.
- Suppress output from bare assignment and postfix/prefix mutation statements
  exactly as PowerShell does; preserve output when syntax explicitly requests
  expression output.
- Make predicate `return` terminate only the predicate scriptblock and retain
  output emitted before the return according to PowerShell truth conversion.
- Ensure `break` exits the targeted switch and `continue` advances the targeted
  switch input even when issued from a predicate nested in `try/finally`.
- Keep exact/wildcard/regex option handling unchanged for non-predicate labels;
  scriptblock predicates evaluate directly and ignore textual match options.
- Validate nested switches restore the outer automatic item before the next
  predicate and action.
- Fix `switch (1,2)` parser progress and represent its condition as a comma
  expression without weakening malformed-input recovery.
- Ensure predicate lowering does not enable unsafe tail-call optimization
  across predicate cleanup boundaries.
- Remove all predicate-fallback statements from user documentation.

## Required tests

- Scalar and multi-item conditions; no matches, one match, multiple matches,
  and per-item `default`.
- `$true`, `$false`, `$null`, empty string, zero, empty collection,
  single-element collection, and multi-element predicate output truth.
- Closure read, local assignment, `++`/`--`, compound assignment, and variable
  restoration across multiple inputs and later REPL submissions.
- Nested predicate switch with distinct `$_`/`$PSItem` values.
- Predicate `return`, labelled/unlabelled `break` and `continue`, action return,
  explicit throw, typed outer catch, and inner/outer `finally` ordering.
- Cancellation before first input and during an infinite predicate loop; catch
  must not intercept cancellation and cleanup must persist.
- Forced tree-interpreter execution using a genuinely unsupported construct,
  proving the same results without relying on predicates to force fallback.
- Parser regression for `(1,2)` and malformed trailing commas with guaranteed
  forward progress.
- Redirected multiline REPL definition/use across submissions.

## Exit criteria

- No predicate-only script chooses `ExecutionEngine.TreeInterpreter`.
- All probe outputs and structured errors match the recorded `pwsh` behavior.
- No predicate execution leaks variables, captures, enumerators, or pending
  transfers.
- Shared definition of done and fresh benchmark gates pass.

## Primary reference

- [about_Switch](https://learn.microsoft.com/en-us/powershell/module/microsoft.powershell.core/about/about_switch?view=powershell-7.6)

## Result

Completed on 2026-07-21. Predicate clauses now compile to explicit bytecode
regions with captured output, PowerShell truth conversion, predicate-local
write restoration, safe unwind through exception regions, and no predicate-only
tree fallback. Bare assignment and mutation statements are silent, while
parenthesized mutations retain explicit expression output. `switch (1, 2)` is
represented by a two-element comma expression; malformed trailing commas emit
a diagnostic and guarantee parser progress.

Compatibility was checked against PowerShell 7.6.0 on Windows using the
current [`about_Switch`](https://learn.microsoft.com/en-us/powershell/module/microsoft.powershell.core/about/about_switch?view=powershell-7.6)
contract. The diagnostic-free probe covered `$null`, empty string, zero, empty
and single-element collections, multiple false outputs, `return`, and local
mutation. PowerShell produced defaults for all scalar/empty false cases,
matched multiple false outputs because the collected result has multiple
elements, retained output before `return`, and left the parent mutation target
unchanged. These results are locked by
`Evaluate_PredicateTruthMatchesPowerShellCollectionRules` and
`Evaluate_PredicateBareMutationsAreSilentAndScoped`.

Additional tests cover nested `$_`/`$PSItem`, textual option independence,
explicit output, labelled predicate `break`/`continue`, nested `finally` order,
explicit throw and typed catch, action return, deterministic cancellation from
inside an infinite predicate loop, cancellation catch exclusion, cleanup and
session reuse, forced interpreter execution through `trap`, multiline
submission completeness, comma parsing, and malformed-input recovery.

Validation evidence from the same machine and power state:

- Release build: zero warnings and zero errors.
- Tests: 301 passed, zero failed, zero skipped (235 language and 66 language
  server tests).
- Deterministic corpus: 100,000 unique scripts passed parser and runtime gates
  in 3.6 seconds.
- `dotnet format Pwr.slnx --verify-no-changes --no-restore`: passed.
- NuGet vulnerable/deprecated audits and npm audit: zero findings.
- Fresh `win-x64` framework-dependent publish, 7,121-byte
  `editors/vscode/test-fixtures/large-demo.ps1`: PWR median 142.90 ms, P95
  182.16 ms; `pwsh` median 348.54 ms, P95 410.24 ms; median speedup 2.44x.
- Sustained parser: 0.112 ms and 96,989 bytes allocated per parse over 10,000
  measured parses.
- Complete document analysis: 10.192 ms and 1,338,080 bytes allocated per
  analysis over 1,000 measured analyses, with zero diagnostics and 25 hints.
- Numeric loop (10,000 iterations): portable VM median 0.302 ms, P95 0.494 ms,
  560 B/execution; CLR-JIT median 0.006 ms, P95 0.009 ms, 304 B/execution;
  CPython 3.13.13 median 0.398 ms, P95 0.749 ms. Portable VM median speedup was
  1.32x; CLR-JIT median speedup was 69.78x.

No predicate-switch-specific limitation remains. The general runtime limits in
the expansion backlog still apply.
