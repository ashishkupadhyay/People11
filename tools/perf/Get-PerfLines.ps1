<#
.SYNOPSIS
    Prints People's performance lines (plan-09 A1) from the app's log files as a table.

.DESCRIPTION
    Finds the installed People package, reads LocalState\logs\people-*.log and keeps the lines
    the Perf logger wrote ("INF Perf: ..."). Each app start begins with "milestone main", so the
    Run column numbers the starts in the files read. Log times are UTC; the Local column converts
    them to this PC's time zone.

    The lines hold numbers and fixed labels only (SEC-LOG-01), so the output can be pasted into
    a report as it is.

.PARAMETER Files
    How many of the newest log files to read (default 0: all of them). The app keeps at most 5
    files of 5 MB and starts a new one when the current one is full, so one app start can span
    several files.

.PARAMETER LastRuns
    Show only the newest N app starts (default: all in the files read).

.PARAMETER Kind
    Show only one kind of line: milestone, stage, chat-open, older-page, memory or startup.

.EXAMPLE
    .\tools\perf\Get-PerfLines.ps1
.EXAMPLE
    .\tools\perf\Get-PerfLines.ps1 -Files 3 -Kind chat-open
.EXAMPLE
    .\tools\perf\Get-PerfLines.ps1 -LastRuns 1 | Format-Table -AutoSize
#>
[CmdletBinding()]
param(
    [int]$Files = 0,
    [int]$LastRuns = 0,
    [ValidateSet('milestone', 'stage', 'chat-open', 'older-page', 'memory', 'startup')]
    [string]$Kind = ''
)

$ErrorActionPreference = 'Stop'

$package = Get-AppxPackage -Name 'AshishKUpadhyay.People' | Select-Object -First 1
if ($null -eq $package) {
    Write-Error 'People is not installed for this user (Get-AppxPackage found no AshishKUpadhyay.People).'
}

$logDir = Join-Path $env:LOCALAPPDATA ("Packages\{0}\LocalState\logs" -f $package.PackageFamilyName)
if (-not (Test-Path $logDir)) {
    Write-Error "No log folder yet: $logDir"
}

# Oldest first. Files rolled in the same second tie on LastWriteTime, so the name breaks the tie
# (people-YYYYMMDD.log, then -1, -2, ...).
$sortKeys = @(
    @{ Expression = 'LastWriteTimeUtc' },
    @{ Expression = { $n = [regex]::Match($_.BaseName, '-(\d+)$'); if ($_.BaseName -match '^people-\d{8}$') { 0 } elseif ($n.Success) { [int]$n.Groups[1].Value } else { 0 } } }
)
$logFiles = @(Get-ChildItem $logDir -Filter 'people-*.log' | Sort-Object $sortKeys)
if ($Files -gt 0) { $logFiles = @($logFiles | Select-Object -Last $Files) }

$pattern = '^(?<time>\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d\.\d{3}Z) INF Perf: (?<line>.*)$'
$run = 0
$rows = foreach ($file in $logFiles) {
    # FileShare.ReadWrite: the app keeps today's file open.
    $stream = [System.IO.File]::Open($file.FullName, 'Open', 'Read', 'ReadWrite, Delete')
    $reader = New-Object System.IO.StreamReader($stream)
    try {
        while ($null -ne ($text = $reader.ReadLine())) {
            $m = [regex]::Match($text, $pattern)
            if (-not $m.Success) { continue }
            $line = $m.Groups['line'].Value
            if ($line.StartsWith('milestone main ')) { $run++ }
            $utc = [DateTime]::ParseExact($m.Groups['time'].Value, "yyyy-MM-dd'T'HH:mm:ss.fff'Z'",
                [Globalization.CultureInfo]::InvariantCulture,
                [Globalization.DateTimeStyles]::AdjustToUniversal -bor [Globalization.DateTimeStyles]::AssumeUniversal)
            [pscustomobject]@{
                Run    = $run
                Local  = $utc.ToLocalTime().ToString('yyyy-MM-dd HH:mm:ss.fff')
                Kind   = ($line -split ' ', 2)[0]
                Detail = $line
            }
        }
    }
    finally {
        $reader.Dispose()
    }
}

if ($Kind) { $rows = $rows | Where-Object Kind -eq $Kind }
if ($LastRuns -gt 0 -and $run -gt 0) {
    $firstRun = [Math]::Max(1, $run - $LastRuns + 1)
    $rows = $rows | Where-Object Run -ge $firstRun
}

if (-not $rows) {
    Write-Host "No Perf lines in $($logFiles.Count) file(s) under $logDir. Is this a build with plan-09 A1?"
    return
}

$rows | Select-Object Run, Local, Detail
