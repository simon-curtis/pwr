---
title: Add bounded asynchronous pipelines
label: wayfinder:task
status: open
blocked_by:
  - Catch filtered script and runtime failures
---

## Question

Replace synchronous pull-only pipeline execution with bounded asynchronous
stage coordination that preserves ordering, success/error streams, per-record
binding, early termination, cancellation, native stdin/stdout concurrency,
backpressure, disposal, and deterministic REPL cleanup without regressing the
synchronous fast path.
