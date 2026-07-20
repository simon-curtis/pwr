# Large diagnostic-free PowerShell fixture for parser, analysis, and editor testing.
using namespace System.Collections.Generic

[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [Parameter(Mandatory = $true)][ValidateNotNullOrEmpty()][string]$RootPath,
    [string]$OutputPath = (Join-Path $RootPath 'artifacts\report.json'),
    [int]$RetryCount = 3,
    [switch]$IncludeHidden,
    [switch]$ContinueOnError
)

enum WorkState : int {
    Pending
    Running = 10
    Complete = 20
    Failed = 30
}

function New-WorkItem {
    param(
        [Parameter(Mandatory = $true)][string]$Name,
        [Parameter(Mandatory = $true)][string]$Path,
        [int]$Priority = 100,
        [hashtable]$Metadata = @{}
    )

    $item = [ordered]@{
        Name = $Name
        Path = $Path
        Priority = $Priority
        State = 'Pending'
        Attempts = 0
        Metadata = $Metadata
        Messages = @()
    }

    return $item
}

function Test-WorkItem {
    param(
        [Parameter(Mandatory = $true)][hashtable]$Item,
        [switch]$RequireMetadata
    )

    if (-not $Item.Name) {
        return $false
    }

    if (-not $Item.Path) {
        return $false
    }

    if ($RequireMetadata -and -not $Item.Metadata) {
        return $false
    }

    return $true
}

function Add-WorkMessage {
    param(
        [Parameter(Mandatory = $true)][hashtable]$Item,
        [Parameter(Mandatory = $true)][string]$Message
    )

    $entry = [ordered]@{
        Time = [System.DateTime]::UtcNow
        Text = $Message
    }
    $Item.Messages = @($Item.Messages, $entry)
    return $Item
}

function Invoke-WorkItem {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][hashtable]$Item,
        [int]$MaximumAttempts = 3,
        [switch]$ContinueAfterFailure
    )

    begin {
        $started = [System.Diagnostics.Stopwatch]::StartNew()
    }

    process {
        $Item.State = 'Running'
        for ($attempt = 1; $attempt -le $MaximumAttempts; $attempt++) {
            $Item.Attempts = $attempt
            try {
                if (-not (Test-Path -LiteralPath $Item.Path)) {
                    throw "Input path was not found: $($Item.Path)"
                }

                $resolved = (Resolve-Path -LiteralPath $Item.Path).Path
                $Item.Metadata.ResolvedPath = $resolved
                $Item.State = 'Complete'
                Add-WorkMessage -Item $Item -Message 'Work completed'
                break
            }
            catch [System.Exception] {
                $Item.State = 'Failed'
                Add-WorkMessage -Item $Item -Message 'Attempt failed'
                if ($attempt -ge $MaximumAttempts) {
                    if (-not $ContinueAfterFailure) {
                        throw
                    }
                    break
                }
            }
        }
    }

    end {
        $started.Stop()
        $Item.Metadata.ElapsedSeconds = $started.Elapsed.TotalSeconds
        return $Item
    }
}

function Get-WorkSummary {
    param(
        [Parameter(Mandatory = $true)][object[]]$Items
    )

    $summary = [ordered]@{
        Total = 0
        Pending = 0
        Running = 0
        Complete = 0
        Failed = 0
        Attempts = 0
    }

    foreach ($item in $Items) {
        $summary.Total += 1
        $summary.Attempts += $item.Attempts
        switch ($item.State) {
            'Pending' { $summary.Pending += 1; break }
            'Running' { $summary.Running += 1; break }
            'Complete' { $summary.Complete += 1; break }
            'Failed' { $summary.Failed += 1; break }
            default { continue }
        }
    }

    return $summary
}

function Write-WorkReport {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][object[]]$Items,
        [Parameter(Mandatory = $true)][hashtable]$Summary,
        [Parameter(Mandatory = $true)][string]$Path
    )

    $parent = [System.IO.Path]::GetDirectoryName($Path)
    if (-not (Test-Path -LiteralPath $parent)) {
        New-Item -ItemType Directory -Path $parent -Force
    }

    $report = [ordered]@{
        GeneratedAt = [System.DateTime]::UtcNow
        RootPath = $RootPath
        Summary = $Summary
        Items = $Items
    }

    $report | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $Path -Encoding utf8NoBOM

    return $Path
}

filter Select-CompletedWork {
    process {
        if ($_.State -eq 'Complete') {
            $_
        }
    }
}

function Invoke-LegacyAudit {
    begin {
        $auditStarted = $true
    }
    process {
        $auditStarted
    }
    end {
        $auditFinished = $true
        $auditFinished
    }
}

$plans = @(
    @{ Name = 'Configuration'; RelativePath = 'config'; Priority = 10 }
    @{ Name = 'Sources'; RelativePath = 'src'; Priority = 20 }
    @{ Name = 'Tests'; RelativePath = 'tests'; Priority = 30 }
    @{ Name = 'Documentation'; RelativePath = 'docs'; Priority = 40 }
    @{ Name = 'Benchmarks'; RelativePath = 'benchmarks'; Priority = 50 }
    @{ Name = 'Editor'; RelativePath = 'editors\vscode'; Priority = 60 }
)

$items = @()
foreach ($plan in $plans) {
    $path = Join-Path $RootPath $plan.RelativePath
    $metadata = @{
        Category = $plan.Name
        Source = 'large-demo'
        Visible = $true
    }

    $item = New-WorkItem -Name $plan.Name -Path $path -Priority $plan.Priority -Metadata $metadata
    if (Test-WorkItem -Item $item -RequireMetadata) {
        $items = @($items, $item)
    }
}

$orderedItems = @($items | Sort-Object Priority, Name | ForEach-Object { $_ })

$results = @()
foreach ($item in $orderedItems) {
    try {
        if ($ContinueOnError) {
            $result = Invoke-WorkItem -Item $item -MaximumAttempts $RetryCount -ContinueAfterFailure
        }
        else {
            $result = Invoke-WorkItem -Item $item -MaximumAttempts $RetryCount
        }
        $results = @($results, $result)
    }
    catch [System.Exception] {
        $item.State = 'Failed'
        Add-WorkMessage -Item $item -Message 'Unhandled work failure'
        $results = @($results, $item)
        if (-not $ContinueOnError) {
            break
        }
    }
    finally {
        $item.Metadata.Processed = $true
    }
}

$visibleResults = @()
foreach ($result in $results) {
    if ($IncludeHidden) {
        $visibleResults = @($visibleResults, $result)
        continue
    }

    if ($result.Metadata.Visible) {
        $visibleResults = @($visibleResults, $result)
    }
}

$completeItems = @($visibleResults | Select-CompletedWork)
$summary = Get-WorkSummary -Items $visibleResults

if ($summary.Failed -gt 0) {
    Write-Warning "One or more work items failed"
}
elseif ($summary.Complete -eq $summary.Total) {
    Write-Verbose "Every work item completed"
}
else {
    Write-Verbose "Some work items remain pending"
}

$writtenPath = Write-WorkReport -Items $visibleResults -Summary $summary -Path $OutputPath

[ordered]@{
    ReportPath = $writtenPath
    TotalCount = $summary.Total
    CompleteCount = $summary.Complete
    FailedCount = $summary.Failed
    SelectedCount = $completeItems.Count
}
