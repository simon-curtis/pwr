# WI-13: Enforce quality, security, and performance gates

## Purpose

This continuous item prevents the expansion from trading correctness,
maintainability, or security for breadth. Apply it to every milestone; do not
defer it to the final audit.

## Required commands

```powershell
dotnet build Pwr.slnx -c Release
dotnet test Pwr.slnx -c Release --no-build
dotnet format Pwr.slnx --verify-no-changes --no-restore
dotnet list Pwr.slnx package --vulnerable --include-transitive
dotnet list Pwr.slnx package --deprecated --include-transitive
Push-Location editors/vscode; npm audit --omit=dev; npm audit; Pop-Location
```

Once the corpus project is integrated, add deterministic smoke/full shard
commands here and in CI. A generated 100,000-script pass supplements targeted
compatibility tests; it does not replace them.

## Mandatory fresh benchmarks

```powershell
dotnet publish src/Pwr.Cli -c Release -r win-x64 --self-contained false -o artifacts/publish/win-x64
dotnet run --project benchmarks/Pwr.Benchmarks -c Release -- --pwr artifacts/publish/win-x64/pwr.exe --script editors/vscode/test-fixtures/large-demo.ps1 --warmup 3 --iterations 20 --require-faster
dotnet run --project benchmarks/Pwr.Benchmarks -c Release -- --profile-parser --script editors/vscode/test-fixtures/large-demo.ps1 --warmup 100 --iterations 10000
dotnet run --project benchmarks/Pwr.Benchmarks -c Release -- --profile-analysis --script editors/vscode/test-fixtures/large-demo.ps1 --warmup 20 --iterations 1000
dotnet run --project benchmarks/Pwr.Benchmarks -c Release -- --profile-runtime --work 10000 --warmup 100 --iterations 1000 --require-faster
```

Report the 7,121-byte fixture size after verifying it has not changed. Record
PWR and `pwsh` median/P95 process latency and speedup, parser/analysis sustained
milliseconds and allocated bytes, and portable VM/CLR-JIT/CPython runtime
results separately.

## Subsystem performance budgets

- Pipelines: throughput, latency, peak queue occupancy, allocations, and shutdown.
- Modules: cold discovery/import and warm qualified/autoload lookup.
- Providers: streamed enumeration/content and wildcard resolution.
- Commands: dispatch/binding overhead and representative object transforms.
- Classes: construction, property access, method dispatch, and type lookup.
- Jobs/remoting/workflows: startup, throughput, fan-out, serialization, memory,
  cancellation, and cleanup at declared concurrency levels.

Budgets must be derived from a same-machine baseline before implementation.
Regressions require root-cause evidence and an explicit decision, not a raised
threshold without explanation.

## Security review checklist

- No new unmaintained/deprecated package when a maintained BCL/platform API exists.
- Module/provider paths are canonicalized and tested for traversal/link attacks.
- Native execution never inserts a shell or recombines raw argv unexpectedly.
- Deserializers are allowlisted, bounded, versioned, and cannot instantiate
  attacker-selected types.
- Remoting uses maintained authenticated transport and never logs secrets.
- Runspaces/jobs/workflows enforce quotas and clean up on cancellation/crash.
- WhatIf/Confirm surrounds every destructive provider action.
- Logs/errors redact credentials, secure strings, tokens, and sensitive headers.

## Exit criteria

- Zero warnings, errors, failed tests, vulnerable packages, deprecated packages,
  formatting drift, and stale documentation at every milestone commit.
- Benchmark evidence names its exact workload and never claims unmeasured general speed.
