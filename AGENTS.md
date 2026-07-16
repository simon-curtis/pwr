# Rules (No Exceptions)

- Zero warnings/errors, do not use prama; fix it
- Zero failing tests
- Zero insecure or no-longer maintained packages (rebuild it if need be)
- Zero undocumented features or stale docs

## Benchmarking speed

- Always benchmark a fresh Release publish; never use an existing artifact as evidence.
- Use the same representative, diagnostic-free PowerShell script for every comparison.
- Measure process startup plus parsing against `pwsh` with:

  ```powershell
  dotnet publish src/Pwr.Cli -c Release -r win-x64 --self-contained false -o artifacts/publish/win-x64
  dotnet run --project benchmarks/Pwr.Benchmarks -c Release -- --pwr artifacts/publish/win-x64/pwr.exe --script <script.ps1> --warmup 3 --iterations 20 --require-faster
  ```

- Measure sustained parser speed, excluding startup and file I/O, with:

  ```powershell
  dotnet run --project benchmarks/Pwr.Benchmarks -c Release -- --profile-parser --script <script.ps1> --warmup 100 --iterations 10000
  ```

- Measure complete language-server document analysis, excluding startup and file I/O, with:

  ```powershell
  dotnet run --project benchmarks/Pwr.Benchmarks -c Release -- --profile-analysis --script <script.ps1> --warmup 20 --iterations 1000
  ```

- Report the fixture and its byte size, PWR and `pwsh` median/P95 latency, median speedup, and sustained milliseconds and allocated bytes per parse or analysis. Compare only runs made on the same machine and power state.
