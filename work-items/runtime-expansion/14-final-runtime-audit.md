# WI-14: Audit the completed runtime expansion

## Objective

Prove the full user goal requirement by requirement. This is a completion audit,
not a search for obvious failures and not permission to redefine completion
around whichever features are easiest to demonstrate.

## Requirements ledger

Create a final table with one row for every explicit capability:

- typed exception filters and catchable eligible VM/runtime failures;
- native predicate-switch bytecode;
- substantially complete native built-in command surface;
- bounded asynchronous pipelines;
- modules and scope isolation;
- providers/drives and provider-backed commands;
- runtime classes and enums;
- runspaces and jobs;
- remoting;
- legacy/extended workflows under the documented compatibility policy;
- PowerShell-compatible persistent REPL and host behavior;
- zero warnings/failures, current docs, secure maintained dependencies;
- fresh Release process/parser/analysis/runtime benchmarks and intentional commits.

For each row identify authoritative evidence: implementation files, ledger
coverage, tests, probe transcript, corpus shard/result, runtime transcript,
resource/leak measurement, security test, documentation, benchmark output, and
commit. Classify evidence as proves, contradicts, incomplete, indirect, or
missing. Anything except “proves” keeps the goal open.

## Integrated matrices

- Cross-subsystem scripts combining modules, classes, providers, pipelines,
  commands, errors, jobs, remoting, and workflow persistence.
- Persistent REPL transcripts covering definition/import/use/redefinition,
  background work, cancellation, receive/reconnect/resume, and shutdown.
- All stream types through local, job, remote, and workflow boundaries.
- Failure injection at parsing, binding, module initialization, provider I/O,
  channel pressure, command execution, serialization, transport, checkpoint,
  cancellation, and final cleanup.
- Platform matrix for Windows/Linux/macOS and explicit unsupported-platform behavior.
- Concurrency/resource matrix at minimum, default, and stress throttle/capacity.
- Security/adversarial matrix for paths, manifests, serialized objects, frames,
  credentials, quotas, and destructive commands.

## Final gates

- Run the complete Release build/test/format/dependency audit commands from WI-13.
- Run the full deterministic corpus in documented shards and retain summaries.
- Publish fresh and run every mandated benchmark plus subsystem benchmarks.
- Confirm README, language design, CLI help, generated command support report,
  editor metadata, work items, and Wayfinder map agree on support and limitations.
- Inspect `git status`, commit history, and produced artifacts. Exclude unrelated
  user work and verify every milestone has an intentional commit.

## Completion rule

The runtime-expansion goal is complete only if every requirements-ledger row is
proved and no required work remains. Green tests are evidence only for behavior
they actually cover. Missing or indirect evidence is not completion.
