# WI-05: Create the executable command compatibility ledger

## Outcome

There is one machine-readable source of truth connecting editor discovery,
runtime registration, aliases, parameter metadata, implementation ownership,
platform support, tests, and documentation for every built-in command.

The registry and its generated report must enforce the quantitative and
capability-gated rules in the
[command-surface completion target](command-surface-target.md).

## Current gap

`src/Pwr.LanguageServer/BuiltInCommands.json` and rich catalog overrides power
editor features, while `EvaluationSession` separately registers runtime
intrinsics and module bootstrap commands. A cataloged command can therefore look supported in hover and still
fail at runtime. That split must end.

## Ledger schema

Each command/alias/function entry records:

- canonical name, kind, owning module, aliases, synopsis, and compatibility tier;
- implementation family and stable runtime handler identifier;
- complete parameter sets, types, positions, aliases, mandatory flags, pipeline
  binding, wildcard support, validations, defaults, and dynamic-parameter owner;
- common/risk parameter support and stream behavior;
- output types by parameter set where knowable;
- platform and provider capability constraints;
- implementation status: native, delegated native executable, compatibility
  shim, intentionally unsupported, or planned;
- conformance fixture IDs, documentation link, and last verified PowerShell version.

## Tooling and enforcement

- Move the schema and loader to a runtime-neutral assembly or generated source
  consumable by both `Pwr.Language` and `Pwr.LanguageServer` without circular
  references.
- Generate runtime registration tables and editor metadata from the same data.
- Validate unique names/aliases, resolvable alias targets, parameter-set
  consistency, handler ownership, documentation URLs, and platform declarations.
- Fail CI when a cataloged executable command has no registered route or when a
  runtime command lacks a ledger entry.
- Generate a human-readable support report grouped by module/family/status.
- Keep the generator deterministic and diff-friendly; do not require `pwsh` at
  normal runtime startup.
- Provide a controlled refresh script that queries a pinned/current `pwsh`
  installation and records version/platform provenance.

## Required tests

- Schema parsing, invalid-entry diagnostics, deterministic generation, and
  round-trip preservation.
- Every alias resolves without cycles and inherits appropriate metadata.
- Every runtime handler is reachable by canonical name and all declared aliases.
- Language-server hover/completion and runtime binding select the same parameter
  set for representative commands.
- Platform-disabled commands remain discoverable with clear status but produce
  a stable runtime error rather than an unresolved-command diagnostic.
- Snapshot/support-report changes are reviewed intentionally.

## Exit criteria

- Zero catalog/runtime drift is mechanically enforced.
- WI-06, WI-07, WI-09, WI-10, and WI-11 add commands only through the ledger.
- The README links the generated support report rather than making manually
  maintained broad completeness claims.
