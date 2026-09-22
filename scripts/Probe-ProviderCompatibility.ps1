param([string]$OutputPath)

$ErrorActionPreference = 'Stop'
$probeRoot = Join-Path ([IO.Path]::GetTempPath()) ('pwr-provider-probe-' + [guid]::NewGuid().ToString('N'))
$registryRoot = 'HKCU:\Software\Pwr.ProviderProbe-' + [guid]::NewGuid().ToString('N')
$result = [ordered]@{
    PowerShellVersion = $PSVersionTable.PSVersion.ToString()
    OS = [Runtime.InteropServices.RuntimeInformation]::OSDescription
    Source = 'scripts/Probe-ProviderCompatibility.ps1'
}
try {
    $null = New-Item -ItemType Directory -Path (Join-Path $probeRoot 'branch1'), (Join-Path $probeRoot 'branch2')
    [IO.File]::WriteAllText((Join-Path $probeRoot 'branch1/a.txt'), 'one')
    [IO.File]::WriteAllText((Join-Path $probeRoot 'branch2/b.txt'), 'two')
    [IO.File]::WriteAllText((Join-Path $probeRoot 'literal[1].txt'), 'brackets')
    [IO.File]::WriteAllText((Join-Path $probeRoot 'literal`[1].txt'), 'backtick')
    $result.SegmentedWildcardNames = @(Get-Item -Path (Join-Path $probeRoot 'branch[1-2]/[ab].txt') | ForEach-Object Name)
    $result.EscapedPathContent = Get-Content -Path (Join-Path $probeRoot 'literal`[1`].txt')
    $result.LiteralPathContent = Get-Content -LiteralPath (Join-Path $probeRoot 'literal`[1].txt')
    $result.UnmatchedWildcardCount = @(Get-Item -Path (Join-Path $probeRoot 'absent*.txt')).Count
    Set-Variable -Name pwrProviderProbeNull -Value $null
    Remove-Item -LiteralPath 'Variable:pwrProviderProbeNull'
    $result.NullVariableRemoved = -not (Test-Path 'Variable:pwrProviderProbeNull')
    Push-Location
    try {
        Set-Location -LiteralPath $probeRoot
        Set-Location Env:
        $nativeDirectory = & pwsh -NoLogo -NoProfile -NonInteractive -Command '[Environment]::CurrentDirectory'
        $result.NativeDirectoryRetainedAcrossProviders = $nativeDirectory.TrimEnd('\', '/') -eq $probeRoot.TrimEnd('\', '/')
    }
    finally { Pop-Location }
    if ($IsWindows) {
        $null = New-Item -Path $registryRoot
        $null = New-ItemProperty -LiteralPath $registryRoot -Name answer -Value 42 -PropertyType DWord
        $null = New-ItemProperty -LiteralPath $registryRoot -Name ValueCount -Value 'user value'
        $result.RegistryInitial = (Get-ItemProperty -LiteralPath $registryRoot).answer
        $result.RegistryUserMetadataName = (Get-ItemProperty -LiteralPath $registryRoot).ValueCount
        Set-ItemProperty -LiteralPath $registryRoot -Name answer -Value 43
        $result.RegistryUpdated = (Get-ItemProperty -LiteralPath $registryRoot).answer
        Remove-ItemProperty -LiteralPath $registryRoot -Name answer
        $result.RegistryValueRemoved = $null -eq (Get-ItemProperty -LiteralPath $registryRoot).answer
    }
    $result.Tests = 'tests/Pwr.Language.Tests/ProviderRuntimeTests.cs'
    $json = $result | ConvertTo-Json -Depth 5
    if ($OutputPath) { [IO.File]::WriteAllText([IO.Path]::GetFullPath($OutputPath), $json + [Environment]::NewLine) }
    $json
}
finally {
    $resolvedProbeRoot = [IO.Path]::GetFullPath($probeRoot)
    $expectedParent = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\', '/')
    if ([IO.Path]::GetDirectoryName($resolvedProbeRoot) -ne $expectedParent -or
        -not [IO.Path]::GetFileName($resolvedProbeRoot).StartsWith('pwr-provider-probe-')) {
        throw 'Refusing to clean an unexpected probe directory.'
    }
    if (Test-Path -LiteralPath $resolvedProbeRoot) { Remove-Item -LiteralPath $resolvedProbeRoot -Recurse -Force }
    if ($IsWindows -and $registryRoot -match '^HKCU:\\Software\\Pwr\.ProviderProbe-[0-9a-f]{32}$' -and
        (Test-Path -LiteralPath $registryRoot)) { Remove-Item -LiteralPath $registryRoot -Recurse -Force }
}
