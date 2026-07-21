# WI-09: Implement runspaces and jobs

## Outcome

PWR can execute isolated concurrent sessions and expose compatible job lifecycle
commands with bounded stream storage, throttling, cancellation, and cleanup.

## Runspace foundation

- Define a runspace as an isolated evaluation session containing scopes,
  modules, providers/drives/locations, preferences, command registry, type table,
  host policy, cancellation root, and owned resources.
- Provide explicit initial-session-state cloning. Immutable catalogs may be
  shared; variables, module instances, locations, jobs, and mutable type data
  must not leak between runspaces.
- Add a runspace pool with minimum/maximum workers, fair acquisition,
  cancellation-aware waiting, health state, and deterministic disposal.
- Integrate class runspace affinity and no-affinity behavior.

## Job model

- Define job and child-job identity, name, command, location, owner runspace,
  creation/start/end times, state, reason, has-more-data, and per-stream buffers.
- Implement atomic transitions for NotStarted, Running, Completed, Failed,
  Stopped, Blocked, Disconnected where applicable; invalid transitions produce
  structured errors.
- Start with thread jobs over runspace pools. Add process-isolated background
  jobs only after serialization and parent/child process ownership are proven.
- Bound every stream buffer. Specify behavior when producers outpace an
  unobserved job: backpressure, spill policy if any, and hard limits.
- Implement `Start-Job`/`Start-ThreadJob`, `Get-Job`, `Receive-Job`, `Wait-Job`,
  `Stop-Job`, `Remove-Job`, and job-aware `Invoke-Command -AsJob` through the ledger.
- Support `Receive-Job -Keep`, repeated receive, auto-remove options, child jobs,
  filters, timeouts, and cancellation.
- Tie job ownership to the creating REPL/runspace. CLI exit stops and disposes
  non-disconnected jobs; no orphaned threads/processes remain.

## Required tests

- State transition table including start failure, runtime failure, stop races,
  repeated stop/remove/receive, and parent aggregation.
- Stream ordering and separation, bounded-buffer behavior, slow/no receiver,
  and large output.
- Runspace isolation for variables, modules, aliases, functions, drives,
  location, preferences, `$Error`, and class static state/affinity.
- Pool throttle limits and fairness under more jobs than workers.
- Cancellation while queued/running/blocked and deterministic process/thread cleanup.
- Persistent REPL job creation, unrelated foreground work, receive, stop, and exit.
- Process job serializer tests once that tier is introduced.

## Exit criteria

- Thread/process/task counts return to baseline after every lifecycle test.
- Job commands are native ledger entries and use bounded pipeline primitives.
- The common runspace abstraction is ready for remoting and workflow execution.

## Primary references

- [about_Job_Details](https://learn.microsoft.com/en-us/powershell/module/microsoft.powershell.core/about/about_job_details?view=powershell-7.6)
- [about_Thread_Jobs](https://learn.microsoft.com/en-us/powershell/module/microsoft.powershell.core/about/about_thread_jobs?view=powershell-7.6)
