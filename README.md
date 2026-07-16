# PWR

**PowerShell compatibility, without the wait.**

PWR is an experimental, performance-first implementation of the PowerShell
Core command-line interface and language runtime.

## Direction

- Preserve `pwsh` compatibility where it matters.
- Make startup and common command execution dramatically faster.
- Measure compatibility and performance with reproducible tests.
- Keep the implementation small enough to understand and improve.

## Architecture

PWR targets .NET 10 and uses a clean language pipeline rather than the existing
PowerShell execution engine:

```text
source -> lexer -> parser -> semantic analysis -> binder -> interpreter
```

The solution contains:

- `src/Pwr.Language` — syntax, semantics, binding, and execution;
- `src/Pwr.Cli` — the `pwr` command and REPL;
- `tests/Pwr.Language.Tests` — executable language specifications.

## Typed PWR

PWR is designed to grow into a gradually typed PowerShell superset. `.ps1`
files use compatibility mode. `.pwr` files opt into static checking and syntax
such as:

```powershell
let $answer: int = 40 + 2
$answer
```

See [the language design](docs/language-design.md) for the compatibility rules
and proposed type-system direction.

## Current executable slice

The scaffold currently executes integer, Boolean, null, and string literals;
variables and assignment; typed declarations; arithmetic; comments; and
parenthesized expressions. Commands, pipelines, member access, and the broader
PowerShell grammar are subsequent compatibility slices.

```powershell
dotnet build Pwr.slnx
dotnet test --solution Pwr.slnx
dotnet run --project src/Pwr.Cli -- --typed -c "let `$x: int = 6 * 7; `$x"
```

Parse a script without binding or executing it:

```powershell
dotnet run --project src/Pwr.Cli -- --parse-only <script.ps1>
```

Publish the ReadyToRun CLI, then compare process startup plus parser latency
against `pwsh` on the same script. Both sides parse and never execute it:

```powershell
dotnet publish src/Pwr.Cli -c Release -r win-x64 --self-contained false -o artifacts/publish/win-x64
dotnet run --project benchmarks/Pwr.Benchmarks -c Release -- --pwr artifacts/publish/win-x64/pwr.exe --script <script.ps1>
```

For sustained parser profiling (excluding process startup and file I/O):

```powershell
dotnet run --project benchmarks/Pwr.Benchmarks -c Release -- --profile-parser --script <script.ps1>
```
