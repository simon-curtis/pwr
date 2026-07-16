[CmdletBinding()]
param(
    [string] $OutputPath = (Join-Path $PSScriptRoot '..\src\Pwr.LanguageServer\BuiltInCommands.json')
)

$ErrorActionPreference = 'Stop'
$moduleNames = @(
    'CimCmdlets'
    'Microsoft.PowerShell.Archive'
    'Microsoft.PowerShell.Core'
    'Microsoft.PowerShell.Diagnostics'
    'Microsoft.PowerShell.Host'
    'Microsoft.PowerShell.Management'
    'Microsoft.PowerShell.PSResourceGet'
    'Microsoft.PowerShell.Security'
    'Microsoft.PowerShell.ThreadJob'
    'Microsoft.PowerShell.Utility'
    'Microsoft.WSMan.Management'
    'PackageManagement'
    'PowerShellGet'
    'PSDiagnostics'
    'PSReadLine'
)

$commands = [System.Collections.Generic.List[object]]::new()
$commandByName = @{}
Get-Command |
    Where-Object { $_.ModuleName -in $moduleNames -or $_.Source -in $moduleNames } |
    Sort-Object Name -Unique |
    ForEach-Object {
        $help = Get-Help $_.Name -ErrorAction SilentlyContinue
        $outputType = @($_.OutputType.Type.Name | Where-Object { $_ } | Select-Object -Unique) -join ' | '
        $metadata = [ordered]@{
            name = $_.Name
            kind = $_.CommandType.ToString()
            module = if ($_.ModuleName) { $_.ModuleName } else { $_.Source }
            outputType = if ($outputType) { $outputType } else { 'object' }
            synopsis = if ($help.Synopsis -and $help.Synopsis -notmatch '^\s*$') {
                ($help.Synopsis -replace '\s+', ' ').Trim()
            } else {
                "Built-in PowerShell $($_.CommandType.ToString().ToLowerInvariant())."
            }
            syntax = $_.Name
        }
        $commands.Add([pscustomobject]$metadata)
        $commandByName[$_.Name] = $metadata
    }

Get-Alias | Sort-Object Name -Unique | ForEach-Object {
    $target = $commandByName[$_.Definition]
    if ($null -eq $target) {
        return
    }

    $commands.Add([pscustomobject][ordered]@{
        name = $_.Name
        kind = 'Alias'
        module = $target.module
        outputType = $target.outputType
        synopsis = "Alias for $($_.Definition)."
        syntax = "$($_.Name) -> $($_.Definition)"
    })
}

$resolvedOutputPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath)
$parent = Split-Path -Parent $resolvedOutputPath
if (-not (Test-Path -LiteralPath $parent)) {
    New-Item -ItemType Directory -Path $parent -Force | Out-Null
}

$catalog = @($commands | Sort-Object name -Unique)
$catalog |
    ConvertTo-Json -Depth 3 |
    Set-Content -LiteralPath $resolvedOutputPath -Encoding utf8NoBOM

Write-Host "Generated $($catalog.Count) built-in command records at $resolvedOutputPath"
