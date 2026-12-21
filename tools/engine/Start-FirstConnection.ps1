<#
.SYNOPSIS
    Connects the new WhatsApp core to a real account, outside People (plan-09 phase B).

.DESCRIPTION
    Links as one more device, receives the chats into its own encrypted folder, and shows numbers
    only. It never sends a message. People and its data are not touched.

    1. .\tools\engine\Start-FirstConnection.ps1            shows the code to scan, then the numbers
    2. Press Enter to stop. Started again, it goes on without a new code
    3. Remove the device on the phone (Settings > Linked devices) when it is no longer needed
    4. .\tools\engine\Start-FirstConnection.ps1 -Remove    deletes the folder

    The numbers are also in numbers.txt in that folder. The code to scan is only ever on the screen.

.PARAMETER Build
    Builds the program (native\whatsapp-bridge\target\engine).

.PARAMETER Remove
    Deletes the folder with everything that was received. Remove the device on the phone first.

.PARAMETER Offline
    Tries out the script without WhatsApp, with a made-up code. Give it a -Folder of its own.
#>
[CmdletBinding(DefaultParameterSetName = 'Run')]
param(
    [Parameter(ParameterSetName = 'Build', Mandatory)] [switch] $Build,
    [Parameter(ParameterSetName = 'Remove', Mandatory)] [switch] $Remove,
    [Parameter(ParameterSetName = 'Run')] [switch] $Offline,
    [string] $Folder = (Join-Path $env:LOCALAPPDATA 'PeopleFirstConnection')
)
$ErrorActionPreference = 'Stop'

$root = Split-Path (Split-Path (Split-Path $PSScriptRoot))
$Folder = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Folder)
$bridge = Join-Path $root 'native\whatsapp-bridge'
$programs = Join-Path $bridge 'target\engine\recorder\deps'

if ($Build) {
    # cargo writes its progress to stderr, which 'Stop' would take for an error when it is redirected.
    $ErrorActionPreference = 'Continue'
    & (Join-Path $bridge 'build_rust.bat') first-connection
    $ErrorActionPreference = 'Stop'
    if ($LASTEXITCODE -ne 0) { throw 'The program did not build.' }
    'Built.'
    return
}

if ($Remove) {
    if (-not (Test-Path -LiteralPath $Folder)) { 'There is nothing to remove.'; return }
    # Only a folder this script made.
    if (-not (Test-Path -LiteralPath (Join-Path $Folder 'numbers.txt'))) { throw "This is not the test's folder: $Folder" }
    Remove-Item -LiteralPath $Folder -Recurse
    'The folder is gone. If the device is still listed on the phone, remove it there too.'
    return
}

$program = Get-ChildItem -Path $programs -Filter 'whatsapp_bridge-*.exe' -ErrorAction SilentlyContinue |
    Sort-Object LastWriteTime | Select-Object -Last 1
if (-not $program) { throw 'The program is not built yet. Run this script with -Build first.' }
# The package that People draws its own code with.
$qrCoder = Get-ChildItem -Path (Join-Path $env:USERPROFILE '.nuget\packages\qrcoder\*\lib\net40\QRCoder.dll') |
    Sort-Object FullName | Select-Object -Last 1
if (-not $qrCoder) { throw 'QRCoder was not found. Build People once, so that its packages are there.' }
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
Add-Type -Path $qrCoder.FullName

function Show-Code([string] $Code) {
    $data = [QRCoder.QRCodeGenerator]::new().CreateQrCode($Code, [QRCoder.QRCodeGenerator+ECCLevel]::L)
    $picture = [QRCoder.PngByteQRCode]::new($data).GetGraphic(8)
    $script:image.Image = [System.Drawing.Image]::FromStream([IO.MemoryStream]::new($picture))
    if (-not $window.Visible) { $window.Show(); $window.Activate() }
}

$window = [System.Windows.Forms.Form]@{
    Text = 'Scan with WhatsApp: Settings > Linked devices > Link a device'
    ClientSize = [System.Drawing.Size]::new(640, 640)
    StartPosition = 'CenterScreen'
    BackColor = 'White'
    ControlBox = $false
}
$image = [System.Windows.Forms.PictureBox]@{ Dock = 'Fill'; SizeMode = 'Zoom' }
$window.Controls.Add($image)

New-Item -ItemType Directory -Force $Folder | Out-Null
# Only one at a time: a second start can't open this file.
$log = [IO.StreamWriter]::new([IO.File]::Open((Join-Path $Folder 'numbers.txt'), 'Append', 'Write', 'Read'))
$log.AutoFlush = $true
$start = [Diagnostics.ProcessStartInfo]@{
    FileName = $program.FullName
    Arguments = 'engine::session::trial::first_connection --exact --ignored --nocapture --test-threads=1'
    UseShellExecute = $false
    CreateNoWindow = $true
    RedirectStandardInput = $true
    RedirectStandardOutput = $true
    RedirectStandardError = $true
}
$start.EnvironmentVariables['PEOPLE_FIRST_CONNECTION'] = $Folder
if ($Offline) { $start.EnvironmentVariables['PEOPLE_FIRST_CONNECTION_OFFLINE'] = '1' }
$process = [Diagnostics.Process]::Start($start)
$errors = $process.StandardError.ReadToEndAsync()

function Write-Number([string] $Text) {
    $line = '{0:HH:mm:ss}  {1}' -f (Get-Date), $Text
    Write-Host $line
    $log.WriteLine($line)
}

Write-Number 'START'
Write-Host 'Press Enter to stop.'
$stopping = $false
$memory = 0
try {
    $next = $process.StandardOutput.ReadLineAsync()
    while ($true) {
        # Keeps the window alive while it waits for the next line.
        [System.Windows.Forms.Application]::DoEvents()
        if (-not $stopping -and -not [Console]::IsInputRedirected -and [Console]::KeyAvailable -and
            [Console]::ReadKey($true).Key -eq 'Enter') {
            $stopping = $true
            Write-Host 'Closing...'
            $process.StandardInput.WriteLine()
        }
        if (-not $process.HasExited) {
            $process.Refresh()
            $memory = [Math]::Max($memory, $process.PeakWorkingSet64)
        }
        if (-not $next.Wait(50)) { continue }
        $line = $next.Result
        if ($null -eq $line) { break }
        if ($line -match '^say (.+)$') { Write-Number $Matches[1] }
        elseif ($line -match '^code (.+)$') { Show-Code $Matches[1] }
        elseif ($line -eq 'code ') { $window.Hide() }
        $next = $process.StandardOutput.ReadLineAsync()
    }
    $process.WaitForExit()
} finally {
    # After Ctrl+C the program notices that nobody listens any more, and closes its files.
    $window.Dispose()
    $process.StandardInput.Close()
}
Write-Number ('MEMORY at most {0:N0} MB' -f ($memory / 1MB))
Write-Number ('FILES {0:N0} MB' -f ((Get-ChildItem -LiteralPath $Folder -File -Recurse | Measure-Object Length -Sum).Sum / 1MB))
if ($process.ExitCode -ne 0) {
    # Only where it stopped: the text of an error could have an ID in it.
    ($errors.Result -split "`r?`n") -match 'panicked at' | Select-Object -First 5 | ForEach-Object { Write-Number "ERROR $_" }
}
$log.Close()
"The numbers are in $(Join-Path $Folder 'numbers.txt')"
