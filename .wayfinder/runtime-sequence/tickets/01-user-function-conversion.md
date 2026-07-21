---
title: Convert typed user-function arguments
label: wayfinder:task
status: open
blocked_by: []
---

## Question

Implement PowerShell-compatible typed argument conversion for user functions
across ordinary bytecode calls, interpreter fallback, direct and mutual tail
rebinding, arrays, enums, null/default values, and binding failures without
regressing frame isolation or persistent-session functions.
