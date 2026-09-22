---
title: Implement the provider and drive runtime
label: wayfinder:task
status: open
assignee: codex
blocked_by:
  - Implement modules and scope isolation
---

## Question

Define and implement provider, drive, path, navigation, item, container, content,
property, wildcard, literal-path, current-location, and error contracts, then
ship compatible FileSystem, Environment, Variable, Function, Alias, Registry
where available, and Certificate where available providers.

## Checkpoint

The 2026-09-22 host API checkpoint adds streaming, path/link and cancellation
regressions, Registry mutation, certificate handle cleanup, and compatibility
probes. The ticket remains open. Exact evidence and remaining requirements are
recorded in [WI-04](../../../work-items/runtime-expansion/04-providers-and-drives.md).
