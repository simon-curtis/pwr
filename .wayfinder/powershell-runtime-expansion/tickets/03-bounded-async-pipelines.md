---
title: Add bounded asynchronous pipelines
label: wayfinder:task
status: closed
assignee: codex
blocked_by:
  - Catch filtered script and runtime failures
---

## Question

Replace synchronous pull-only pipeline execution with bounded asynchronous
stage coordination that preserves ordering, success/error streams, per-record
binding, early termination, cancellation, native stdin/stdout concurrency,
backpressure, disposal, and deterministic REPL cleanup without regressing the
synchronous fast path.

## Resolution

Implemented a public bounded async command surface and completion API backed by
named, bounded-channel execution plans. Managed and native stages now share
ordered failure propagation, cancellation, stream separation, and deterministic
cleanup; direct synchronous pipelines remain allocation-light. All correctness,
corpus, Release, security, documentation, and fresh-publish performance gates
passed, with every async benchmark capped at its configured 32 records.
