---
title: Implement modules and scope isolation
label: wayfinder:task
status: closed
assignee: codex
blocked_by:
  - Catch filtered script and runtime failures
---

## Question

Implement script and manifest module discovery, import/remove/reload, exported
commands and variables, module/private/script/local/global scopes, qualified
command lookup, autoloading, nested modules, persistent REPL interaction, and
diagnostic/error behavior with cache invalidation and cycle safety.

## Resolution

Implemented public session scope/module services, constrained manifest parsing,
versioned discovery, isolated state, required/nested modules, selective exports,
aliases, prefixes, no-clobber, qualified lookup, local/global publication,
autoload preferences and caches, concurrent exactly-once initialization,
cycle/failure handling, reload, and removal. Bytecode and fallback paths share
scope access, binary modules have an explicit adapter-only policy, and all
correctness, corpus, security, documentation, and fresh-publish performance
gates pass.
