<#
.SYNOPSIS
    Records how busy People's UI thread is while you open a few chats (plan-09 C4, item 8).

.DESCRIPTION
    Uses the WinApp CLI's recorder (`winapp perf`), which attaches to the running People
    and records WinUI's own timing events for that one process only: parsing, layout,
    rendering, image decoding and garbage collections. No administrator rights, no download,
    nothing sent anywhere. The recording stays in a folder on this PC, which the script prints.

    The raw recording can hold element names, resource keys, file paths and URIs from the
    app (Microsoft's guide for `winapp perf`). It doesn't record what you type or the text
    of your messages as such, but treat the folder as private: don't send it to anyone.
    Claude reads only timings and function or element names from it, puts numbers only in
    reports, and deletes the folder once read.

    Steps:
      1. Start People and wait for the chat list. Open no chat yet.
      2. Run this script in a PowerShell window.
      3. When it says "Recording", open the chats it lists, one after another, waiting
         about 5 seconds in each until its photos show.
      4. Come back to this window and press Enter. The script stops the recording.

.PARAMETER App
    The process to record. Default: People.

.PARAMETER Seconds
    The longest the recording runs (1 to 300). Default: 120. Pressing Enter stops it sooner.

.PARAMETER Folder
    Where the recording goes; it must not exist yet. Default: a new people-speed folder in
    your temporary folder.

.PARAMETER WaitSeconds
    For testing: stop after this many seconds instead of waiting for Enter.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\Record-ChatSpeed.ps1
#>
[CmdletBinding()]
param(
    [string] $App = 'People',
    [ValidateRange(1, 300)] [int] $Seconds = 120,
    [string] $Folder = '',
    [int] $WaitSeconds = 0
)

$ErrorActionPreference = 'Stop'

function Invoke-WinApp {
    # Runs winapp with --json and returns the parsed answer; a failure stops the script.
    param([string[]] $Arguments)
    $out = & winapp @Arguments --json 2>&1 | ForEach-Object { "$_" }
    $text = ($out -join "`n").Trim()
    $start = $text.IndexOf('{')
    if ($LASTEXITCODE -ne 0 -or $start -lt 0) {
        throw "winapp $($Arguments[0]) $($Arguments[1]) failed: $text"
    }
    return $text.Substring($start) | ConvertFrom-Json
}

if (-not (Get-Command winapp -ErrorAction SilentlyContinue)) {
    throw 'The WinApp CLI (winapp) is not installed or not on PATH.'
}
$process = @(Get-Process -Name $App -ErrorAction SilentlyContinue)
if ($process.Count -ne 1) {
    throw "Start $App first, wait for the chat list, and open no chat yet. Found $($process.Count) running."
}

$stamp = (Get-Date).ToString('yyyyMMdd-HHmmss')
$folder = if ($Folder) { $Folder } else { Join-Path ([IO.Path]::GetTempPath()) "people-speed-$stamp" }
if (Test-Path $folder) { throw "$folder already exists; the recording needs a new folder." }

$started = Invoke-WinApp @('perf', 'start', '--app', "$($process[0].Id)", '--output', $folder,
    '--duration-sec', "$Seconds", '--max-size-mib', '1024')
$id = $started.captureId
if (-not $id) { $id = $started.id }
if (-not $id) { throw "winapp perf start gave no capture id: $($started | ConvertTo-Json -Compress -Depth 4)" }

$null = Invoke-WinApp @('perf', 'mark', $id, '--name', 'scenario-start')
$utc = (Get-Date).ToUniversalTime().ToString('HH:mm:ss')
Write-Host ''
Write-Host "Recording (started $utc UTC; it stops by itself after $Seconds s)." -ForegroundColor Green
Write-Host 'In People, open these, about 5 seconds each, until the photos show:'
Write-Host '  1. a group with many photos'
Write-Host '  2. a chat of two with photos'
Write-Host '  3. the first group again'
Write-Host '  4. any chat you haven''t opened since People started'
Write-Host '  5. in the group with photos, scroll up a few screens'
Write-Host ''
if ($WaitSeconds -gt 0) {
    Start-Sleep -Seconds $WaitSeconds
} else {
    $null = Read-Host 'Then come back here and press Enter'
}

$null = Invoke-WinApp @('perf', 'mark', $id, '--name', 'scenario-end')
$stopped = Invoke-WinApp @('perf', 'stop', $id)

$bytes = (Get-ChildItem $folder -Recurse -File | Measure-Object Length -Sum).Sum
Write-Host ''
Write-Host ('Stopped. {0:N1} MB in {1}' -f ($bytes / 1MB), $folder) -ForegroundColor Green
if ($stopped.stopReason) { Write-Host "Stop reason: $($stopped.stopReason)" }
Write-Host 'Tell Claude the recording is done. Leave People open or quit it, as you like.'
