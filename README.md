# PWR

**PowerShell compatibility, without the wait.**

PWR is an experimental, performance-first implementation of the PowerShell
Core command-line interface and language runtime.

## Direction

- Preserve `pwsh` compatibility where it matters.
- Make startup and common command execution dramatically faster.
- Measure compatibility and performance with reproducible tests.
- Keep the implementation small enough to understand and improve.

## Status

The project is at the design stage. The first milestone will define a narrow,
testable compatibility slice before selecting the implementation architecture.
