# WI-12: Preserve REPL and host compatibility

## Outcome

Every subsystem works in a long-lived interactive session with PowerShell-like
submission completeness, state persistence, streams, host interaction,
cancellation, and cleanup. The REPL is not treated as a one-shot script runner
inside a loop.

## Host abstraction

- Introduce a host interface for output/error stream rendering, prompts,
  confirmation, credentials/secure input, progress, nested prompts, terminal
  dimensions/capabilities, cancellation, and noninteractive policy.
- Keep runtime objects and formatting records separate from terminal text until
  the host boundary.
- Never block noninteractive stdin for Confirm/Inquire/credential requests;
  return a documented structured error or configured default.
- Serialize terminal writes while allowing runtime stages/jobs to remain
  concurrent. Progress updates must not corrupt success/error text.

## Persistent-session state

- Define which state persists: variables, functions, aliases, modules, drives,
  locations, preferences, types/classes, jobs, remote sessions, workflows,
  `$Error`, and command history where implemented.
- Define which transient state resets per submission: cancellation source,
  pipeline execution plan, catch/switch automatic variables, pending transfers,
  temporary formatting state, and invocation-specific common parameters.
- Make failed/incomplete submissions transactional where PowerShell does not
  publish partial declarations or module/type state.
- Preserve redefinition rules for functions versus stable class/type identity.

## Submission and interaction tests

- Multiline functions, classes, modules, try/catch, predicate switch, pipelines,
  workflow declarations in enabled mode, and malformed/incomplete recovery.
- Define in one submission and consume/redefine/remove in later submissions for
  every persistent state category.
- Ctrl+C during parser wait, synchronous loops, blocked pipeline stages, native
  processes, jobs, remoting, confirmation, and workflow waits; the next command
  must succeed.
- EOF with complete/incomplete buffered input and deterministic exit status.
- Redirected stdin/stdout/stderr parity and no ANSI/control sequences when not a TTY.
- Concurrent background job/progress output while typing or running foreground work.
- REPL exit disposes owned jobs, runspaces, sessions, workflows, processes,
  channels, providers, files, sockets, and cancellation registrations.

## Exit criteria

- A versioned end-to-end transcript suite compares normalized PWR and `pwsh`
  sessions for current features.
- No subsystem closes with only one-shot `Compilation.Evaluate()` evidence.
- Repeated cancellation/shutdown tests leave no growing handle, task, thread,
  process, or memory count.
