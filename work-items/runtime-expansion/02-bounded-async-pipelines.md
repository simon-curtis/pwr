# WI-02: Add bounded asynchronous pipelines

## Outcome

PWR can coordinate concurrently producing/consuming pipeline stages with
bounded memory and deterministic shutdown while retaining the allocation-light
synchronous fast path for simple in-process pipelines.

## Architecture deliverables

- Introduce a pipeline execution plan with explicit stage identity, stream
  ports, cancellation ownership, and completion/error state.
- Use bounded channels or an equivalent maintained BCL primitive. Capacity is
  configurable internally and has a conservative default; an unbounded queue
  is not an acceptable fallback.
- Keep a direct synchronous pull path when every stage is synchronous and no
  native process, async command, fan-out, or buffering requirement is present.
- Define one record envelope for success output plus sequence metadata; keep
  error/warning/verbose/debug/information/progress streams separate rather than
  encoding them as success objects.
- Make parameter binding a consumer-stage operation so backpressure applies
  before handlers accumulate converted records.
- Integrate native stdin writing, stdout reading, stderr reading, process exit,
  and early process-tree termination into the same lifecycle.
- Propagate the first terminating failure while allowing already-emitted
  records and all required cleanup/finally work to complete in PowerShell order.
- Ensure downstream early termination cancels or disposes every upstream stage
  and cannot leave a blocked writer, child process, or background task.
- Provide deterministic completion primitives for REPL shutdown and future job
  and remoting consumers.

## Required tests

- Producer faster than consumer and consumer faster than producer, with an
  observed maximum buffered-record count no larger than configured capacity.
- Empty, scalar, collection, infinite, throwing, and cancellation-aware sources.
- Per-record conversion/binding failure continues later records unless
  escalated; `-ErrorAction Stop` terminates and is catchable.
- Downstream `Select-Object -First`-style termination proves upstream lazy
  enumerators and native processes stop immediately.
- Cancellation while a writer is blocked on a full buffer and while a reader
  is blocked on an empty buffer.
- Multiple native/managed stage combinations with large stdout/stderr and
  concurrent stdin to prove no pipe deadlock.
- Ordering and stream separation under concurrent stage completion.
- Repeated REPL cancellation followed by a successful command, proving no
  stale task or cancellation token remains.

## Performance gates

- Synchronous fast-path throughput and allocation must not regress materially
  from the pre-channel implementation.
- Add sustained 1, 4, and N-stage benchmarks for cheap records, conversion-heavy
  records, and native-process streaming. Report throughput, median/P95
  completion, peak buffer occupancy, and allocations.

## Exit criteria

- Every queue is demonstrably bounded.
- Cancellation and disposal tests are deterministic and leave zero live stages.
- Existing raw native argv and `$LASTEXITCODE` behavior remains intact.
- WI-06, WI-07, and WI-09 can consume the pipeline API without private hooks.

## Result

Completed 2026-07-21. PWR now exposes bounded asynchronous command registration,
pipeline capacity and completion controls, named stage and occupancy metrics,
and separate success, error, warning, verbose, debug, information, and progress
streams. A shared execution plan coordinates managed stages and native stdin,
stdout, stderr, exit, cancellation, and process-tree cleanup. Fully synchronous
managed pipelines continue to use direct pull execution.

Compatibility was checked against PowerShell 7.6: non-terminating record errors
continue, `-ErrorAction Stop` is catchable, already-written success records are
retained before a terminating failure, and upstream `finally` cleanup runs on
early termination. These behaviors follow Microsoft's current
[about_Error_Handling](https://learn.microsoft.com/powershell/module/microsoft.powershell.core/about/about_error_handling),
[about_Output_Streams](https://learn.microsoft.com/powershell/module/microsoft.powershell.core/about/about_output_streams),
and [about_Redirection](https://learn.microsoft.com/powershell/module/microsoft.powershell.core/about/about_redirection)
contracts.

Deterministic tests cover fast/slow imbalance, bounded full and empty buffers,
empty/scalar/collection/infinite/throwing sources, binding continuation and
escalation, stream separation, bytecode/fallback consumption, repeated session
cancellation, native early termination, and concurrent native stdin/stdout/
stderr. They leave zero live stages. Release validation passed 247 language
tests, 66 language-server tests, and 100,000 generated corpus programs with
zero warnings or errors.

On the 7,121-byte `large-demo.ps1` fixture, the fresh Release publish parsed in
131.34 ms median / 153.58 ms P95 versus `pwsh` at 357.93 ms / 417.66 ms, a
2.73x median speedup. Sustained parsing was 0.130 ms and 96,988 allocated bytes
per parse; full analysis was 14.910 ms and 1,338,913 bytes per analysis.

The 1,000-record pipeline probe (capacity 32, three warmups, ten measurements)
observed a peak of 32 records for every asynchronous workload. Cheap async
stages measured 2.917/6.922 ms median/P95 at one stage, 4.807/7.048 ms at four,
and 8.458/10.367 ms at eight. Conversion stages measured 3.485/4.222 ms,
5.566/6.125 ms, and 8.575/20.067 ms. Native stages measured 395.840/410.736 ms,
664.402/738.806 ms, and 1045.907/1139.762 ms. Synchronous allocations remained
781,696, 2,903,638, and 5,734,532 bytes for one, four, and eight stages,
respectively; the synchronous path allocated no channel buffers.
