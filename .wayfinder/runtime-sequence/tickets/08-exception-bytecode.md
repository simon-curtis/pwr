---
title: Lower try catch and finally to bytecode
label: wayfinder:task
status: closed
assignee: codex
blocked_by:
  - Lower switch statements to bytecode
---

## Question

Add bytecode exception regions and unwind semantics for `try`, `catch`, and
`finally`, including return/break/continue/throw interaction, error output,
cancellation, nested regions, and persistent-session cleanup.
