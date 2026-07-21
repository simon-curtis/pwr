---
title: Trampoline tail calls across REPL submissions
label: wayfinder:task
status: closed
assignee: codex
blocked_by:
  - Convert typed user-function arguments
---

## Question

Extend allocation-bounded tail-call trampolining across compiled programs held
by one evaluation session while preserving function redefinition, globals,
parameter conversion, cancellation, and correct ordinary-frame behaviour.
