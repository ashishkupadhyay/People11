<#
.SYNOPSIS
    Records one run of People for replay tests (plan-09 A3, REL-TEST-02).

.DESCRIPTION
    The recorder exists only in a special WhatsApp bridge that only Debug builds of People use
    (SEC-REL-01). It removes names, numbers, text, pictures and media keys before it writes, and
    it records only when this script asked for it, for one run of the app.

    1. .\tools\fixtures\Record-Fixtures.ps1 -Build     builds that bridge
    2. Deploy People in Debug from Visual Studio, then quit it from the tray
    3. .\tools\fixtures\Record-Fixtures.ps1            asks for a recording
    4. Open People and use it; Quit from the tray ends the recording
    5. .\tools\fixtures\Record-Fixtures.ps1 -Show      lists the recordings
    6. .\tools\fixtures\Record-Fixtures.ps1 -Remove    takes the special bridge away again

    Recordings go to native\fixtures-local, which Git ignores. Keep them on this PC.

.PARAMETER Build
    Builds the bridge with the recorder (native\whatsapp-bridge\target\recorder).

.PARAMETER Show
    Lists the recordings: counts and sizes only.

.PARAMETER Remove
    Takes back a recording that was asked for but not started, and deletes the special bridge,
    so the next Debug build uses the normal one. Recordings stay.
#>
[CmdletBinding(DefaultParameterSetName = 'Record')]
param(
    [Parameter(ParameterSetName = 'Build', Mandatory)] [switch] $Build,
    [Parameter(ParameterSetName = 'Show', Mandatory)] [switch] $Show,
    [Parameter(ParameterSetName = 'Remove', Mandatory)] [switch] $Remove
)
$ErrorActionPreference = 'Stop'

$root = Split-Path (Split-Path (Split-Path $PSScriptRoot))
$bridge = Join-Path $root 'native\whatsapp-bridge'
$recorderDll = Join-Path $bridge 'target\recorder\whatsapp_bridge.dll'
$recordings = Join-Path $root 'native\fixtures-local'

function Get-SwitchFile {
    $package = Get-AppxPackage -Name 'AshishKUpadhyay.People' | Select-Object -First 1
    if (-not $package) { throw 'People is not installed for this user. Deploy it in Debug first.' }
    # Where Windows keeps the packaged app's %LOCALAPPDATA%\People, next to the session database.
    $folder = Join-Path $env:LOCALAPPDATA ("Packages\{0}\LocalCache\Local\People" -f $package.PackageFamilyName)
    if (-not (Test-Path -LiteralPath $folder)) { throw 'Open People once first, so that its data folder exists.' }
    [pscustomobject]@{ Path = Join-Path $folder 'record-fixtures.txt'; Installed = $package.InstallLocation }
}

if ($Build) {
    # cargo writes its progress to stderr, which 'Stop' would take for an error when it is redirected.
    $ErrorActionPreference = 'Continue'
    & (Join-Path $bridge 'build_rust.bat') recorder
    $ErrorActionPreference = 'Stop'
    if ($LASTEXITCODE -ne 0) { throw 'The bridge did not build.' }
    # An unchanged build keeps its old date, and the project file takes the newer bridge.
    (Get-Item -LiteralPath $recorderDll).LastWriteTime = Get-Date
    'Built. Now deploy People in Debug.'
    return
}

if ($Show) {
    if (-not (Test-Path -LiteralPath $recordings)) { 'No recordings yet.'; return }
    Get-ChildItem -LiteralPath $recordings -Directory | Sort-Object Name | ForEach-Object {
        $files = Get-ChildItem -LiteralPath $_.FullName -File
        $events = Join-Path $_.FullName 'events.jsonl'
        $lines = @(Get-Content -LiteralPath $events -Encoding UTF8)
        [pscustomobject]@{
            Recording     = $_.Name
            Started       = $_.CreationTime
            Events        = [Math]::Max(0, $lines.Count - 1)
            HistoryChunks = @($files | Where-Object Name -like 'history-*.pb').Count
            Dropped       = @($lines | Where-Object { $_ -like '*"dropped":true*' }).Count
            MB            = [Math]::Round(($files | Measure-Object Length -Sum).Sum / 1MB, 1)
        }
    }
    return
}

if ($Remove) {
    $switch = try { (Get-SwitchFile).Path } catch { $null }
    foreach ($file in @($switch, $recorderDll)) {
        if ($file -and (Test-Path -LiteralPath $file)) { Remove-Item -LiteralPath $file }
    }
    'The recorder is gone. Build People again to use the normal bridge. Recordings were kept.'
    return
}

$target = Get-SwitchFile
$installedDll = Join-Path $target.Installed 'whatsapp_bridge.dll'
if (-not (Test-Path -LiteralPath $installedDll) -or
    -not [IO.File]::ReadAllText($installedDll).Contains('record-fixtures.txt')) {
    throw 'The installed People has no recorder. Run this script with -Build, deploy People in Debug, then try again.'
}
New-Item -ItemType Directory -Force $recordings | Out-Null
[IO.File]::WriteAllText($target.Path, $recordings)
if (Get-Process -Name People -ErrorAction SilentlyContinue) {
    'People is running. Quit it from the tray and open it again: the recording starts then.'
} else {
    'Ready. The next start of People is recorded, until you quit it from the tray.'
}
