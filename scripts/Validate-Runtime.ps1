param(
    [switch]$Benchmarks,
    [ValidateRange(1, 100000)][int]$CorpusCount = 100000
)

$ErrorActionPreference = 'Stop'
$repositoryRoot = Split-Path $PSScriptRoot -Parent

function Invoke-Checked {
    param([string]$Program, [string[]]$Arguments)
    & $Program @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Program failed with exit code $LASTEXITCODE." }
}

function Assert-PackageHealth {
    param([ValidateSet('vulnerable', 'deprecated')][string]$Check)
    $json = & dotnet list Pwr.slnx package "--$Check" --include-transitive --format json --no-restore
    if ($LASTEXITCODE -ne 0) { throw "NuGet $Check audit failed with exit code $LASTEXITCODE." }
    $report = ($json -join [Environment]::NewLine) | ConvertFrom-Json -AsHashtable
    if ($report.version -ne 1 -or -not $report.projects -or $report.logs.Count -gt 0) {
        throw "NuGet $Check audit returned an incomplete report: $json"
    }
    $findings = @(
        foreach ($project in $report.projects) {
            foreach ($framework in $project.frameworks) {
                foreach ($package in @($framework.topLevelPackages) + @($framework.transitivePackages)) {
                    if ($null -ne $package) { "$($project.path): $($package.id) $($package.resolvedVersion)" }
                }
            }
        }
    )
    if ($findings.Count -gt 0) { throw "NuGet $Check packages found:`n$($findings -join [Environment]::NewLine)" }
    Write-Output "NuGet $Check audit: no direct or transitive findings."
}

if ($Benchmarks -and -not $IsWindows) {
    throw 'The prescribed win-x64 process benchmark requires Windows. Run correctness gates without -Benchmarks here.'
}

Push-Location -LiteralPath $repositoryRoot
try {
    Invoke-Checked dotnet @('build', 'Pwr.slnx', '-c', 'Release', '--warnaserror')
    Invoke-Checked dotnet @('test', '--solution', 'Pwr.slnx', '-c', 'Release', '--no-build')
    Invoke-Checked dotnet @('format', 'Pwr.slnx', '--verify-no-changes', '--no-restore')
    Invoke-Checked dotnet @('run', '--project', 'tests/Pwr.Corpus', '-c', 'Release', '--no-build', '--', '--count', "$CorpusCount")
    Assert-PackageHealth vulnerable
    Assert-PackageHealth deprecated
    Push-Location -LiteralPath (Join-Path $repositoryRoot 'editors/vscode')
    try {
        Invoke-Checked npm @('ci')
        Invoke-Checked npm @('audit', '--omit=dev')
        Invoke-Checked npm @('audit')
        Invoke-Checked npm @('run', 'compile')
    }
    finally { Pop-Location }

    if ($Benchmarks) {
        $fixture = 'editors/vscode/test-fixtures/large-demo.ps1'
        Write-Output "Benchmark fixture: $fixture ($((Get-Item -LiteralPath $fixture).Length) bytes)."
        Invoke-Checked dotnet @('publish', 'src/Pwr.Cli', '-c', 'Release', '-r', 'win-x64', '--self-contained', 'false', '-o', 'artifacts/publish/win-x64')
        $benchmark = @('run', '--project', 'benchmarks/Pwr.Benchmarks', '-c', 'Release', '--')
        Invoke-Checked dotnet ($benchmark + @('--pwr', 'artifacts/publish/win-x64/pwr.exe', '--script', $fixture, '--warmup', '3', '--iterations', '20', '--require-faster'))
        Invoke-Checked dotnet ($benchmark + @('--profile-parser', '--script', $fixture, '--warmup', '100', '--iterations', '10000'))
        Invoke-Checked dotnet ($benchmark + @('--profile-analysis', '--script', $fixture, '--warmup', '20', '--iterations', '1000'))
        Invoke-Checked dotnet ($benchmark + @('--profile-runtime', '--work', '10000', '--warmup', '100', '--iterations', '1000', '--require-faster'))
        Invoke-Checked dotnet ($benchmark + @('--profile-provider', '--records', '1000', '--warmup', '10', '--iterations', '100'))
    }
}
finally { Pop-Location }
