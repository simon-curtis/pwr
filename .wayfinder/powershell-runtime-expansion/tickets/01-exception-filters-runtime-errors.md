---
title: Catch filtered script and runtime failures
label: wayfinder:task
status: open
---

## Question

Implement PowerShell-compatible catch filters and a terminating-error model that
allows eligible VM, command, conversion, and runtime failures to be caught while
preserving finally unwinds, rethrow identity, error records, cancellation
semantics, nested regions, fallback behavior, and persistent-session cleanup.
