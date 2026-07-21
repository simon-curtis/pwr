# WI-11: Implement durable workflows

## Compatibility decision

PowerShell Workflow was removed from PowerShell Core 6 and is absent from
current `pwsh`. The user-requested workflow subsystem therefore cannot be
described as current PowerShell 7.6 compatibility. PWR should implement it as
an explicit legacy Windows PowerShell-compatible/extended subsystem, gated by
a documented language option, while ordinary `.ps1` behavior remains compatible
with current `pwsh` where the keyword is unsupported.

This policy must be confirmed in code, CLI help, documentation, file-mode
defaults, and tests before broad workflow implementation begins.

## Outcome

Workflow declarations lower to a serializable durable execution plan supporting
sequence, parallelism, suspension, checkpoints, restart/recovery, jobs,
remoting, bounded streams, cancellation, and safe persisted state.

## Detailed tasks

- Replace generic workflow syntax with dedicated declarations, parameters,
  activities, `sequence`, `parallel`, `foreach -parallel`, `inlinescript`,
  suspend/checkpoint/resume constructs, and recovery diagnostics.
- Add workflow semantic restrictions before execution: serializable variables,
  supported expressions/commands, deterministic activity identities, valid
  control flow, and prohibited host/process state.
- Lower workflows to a versioned activity graph with explicit inputs, outputs,
  dependencies, retry policy, compensation/cleanup, idempotency marker,
  cancellation, and checkpoint boundaries.
- Execute activities through WI-09 runspaces/jobs and WI-10 remote sessions with
  global/per-target throttle controls and WI-02 bounded streams.
- Define an atomic persistence store abstraction. Checkpoints include workflow
  definition hash/version, graph cursor, serializable variables, stream offsets,
  pending timers/retries, target/session references, and security context IDs.
- Use crash-safe write/replace and corruption detection. Persisted data is
  untrusted input on resume and must pass serializer limits and policy checks.
- Define restart behavior after code/module version changes. Never resume into
  a semantically different workflow silently.
- Implement lifecycle commands for invoke, get, suspend, resume, stop, remove,
  and receive through the ledger.

## Required tests

- Sequential and parallel graphs, nested parallelism, throttling, ordering,
  errors, retries, cancellation, and cleanup.
- Checkpoint then process termination; restart resumes exactly once from the
  correct boundary without duplicating completed side effects.
- Corrupt/truncated/oversized/old-version state and definition hash mismatch.
- Variable/class/error/stream serialization and remote activity origin.
- Credential references are indirect and never serialized as plaintext.
- REPL ownership and CLI shutdown for running/suspended workflows.
- Current `pwsh` mode rejects or treats workflow syntax according to the chosen
  compatibility policy; legacy/extended mode behavior is documented separately.

## Exit criteria

- Durability is proven with kill-and-restart integration tests, not only
  in-memory suspend/resume.
- Every activity and persisted object is bounded, versioned, and policy checked.
- Documentation clearly distinguishes legacy workflow compatibility from the
  current PowerShell Core surface.

## Primary reference

- [PowerShell 7 differences: Workflow removed](https://learn.microsoft.com/en-us/powershell/scripting/whats-new/differences-from-windows-powershell?view=powershell-7.5)
