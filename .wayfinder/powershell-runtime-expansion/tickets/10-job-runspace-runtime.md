---
title: Implement runspaces and background jobs
label: wayfinder:task
status: open
blocked_by:
  - Add bounded asynchronous pipelines
  - Implement modules and scope isolation
  - Turn the command catalog into an executable compatibility ledger
---

## Question

Implement isolated runspaces and the job lifecycle, including start, receive,
wait, stop, remove, child jobs, state transitions, stream buffering, throttling,
cancellation, serialization boundaries, module initialization, cleanup, and
REPL ownership with compatible job commands.
