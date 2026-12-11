<#
.SYNOPSIS
TEMPORARY (#52 step 4, removed before merge): start time of speaker-buddy.exe variants.

.DESCRIPTION
For each exe, in the given order: starts it as a tray program (--no-auto-start, no serial port)
and measures the wall time from the start until it holds its stop signal Local\SpeakerBuddy-Stop,
which it creates right after taking the single-instance mutex. Then it sets that signal and waits
for the exit, so the next run starts clean. The first run of each exe after a reboot is the cold
start; the later runs are warm. Also measures --help (process start to exit).

No other speaker-buddy.exe may run (checked). Prints a table and, on GitHub, the job summary.

.EXAMPLE
pwsh -NoProfile -File tools/measure-start.ps1 -Exe C:/m/compressed/speaker-buddy.exe, C:/m/uncompressed/speaker-buddy.exe -Runs 5
#>
param(
    [Parameter(Mandatory)] [string[]] $Exe,
    [int] $Runs = 10
)

$ErrorActionPreference = 'Stop'

if (Get-Process -Name 'speaker-buddy' -ErrorAction SilentlyContinue) {
    Write-Output 'speaker-buddy.exe is already running: stop it first ("Stop and release port")'
    exit 2
}

function Test-StopSignal {
    $handle = $null
    $found = [System.Threading.EventWaitHandle]::TryOpenExisting('Local\SpeakerBuddy-Stop', [ref] $handle)
    if ($found) { $handle.Dispose() }
    return $found
}

function Measure-Tray([string] $Path) {
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    $process = Start-Process -FilePath $Path -ArgumentList '--no-auto-start' -PassThru
    while (-not (Test-StopSignal)) {
        if ($process.HasExited) { throw "$Path exited with $($process.ExitCode) before it was ready" }
        if ($watch.Elapsed.TotalSeconds -gt 120) { throw "$Path not ready after 120 s" }
        Start-Sleep -Milliseconds 20
    }
    $ready = $watch.Elapsed.TotalMilliseconds
    $handle = $null
    if ([System.Threading.EventWaitHandle]::TryOpenExisting('Local\SpeakerBuddy-Stop', [ref] $handle)) {
        [void] $handle.Set()
        $handle.Dispose()
    }
    if (-not $process.WaitForExit(30000)) {
        Stop-Process -Id $process.Id -Force
        throw "$Path did not stop within 30 s"
    }
    return $ready
}

function Measure-Help([string] $Path) {
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    $process = Start-Process -FilePath $Path -ArgumentList '--help' -PassThru -Wait -WindowStyle Hidden
    return $watch.Elapsed.TotalMilliseconds
}

function Get-Median([double[]] $Values) {
    $sorted = $Values | Sort-Object
    $n = $sorted.Count
    if ($n % 2) { return $sorted[($n - 1) / 2] }
    return ($sorted[$n / 2 - 1] + $sorted[$n / 2]) / 2
}

$rows = foreach ($path in $Exe) {
    $full = (Resolve-Path -LiteralPath $path).Path
    $sizeMb = (Get-Item -LiteralPath $full).Length / 1MB
    $tray = @()
    for ($i = 0; $i -lt $Runs; $i++) {
        $tray += Measure-Tray $full
        Start-Sleep -Seconds 1
    }
    $help = @()
    for ($i = 0; $i -lt $Runs; $i++) {
        $help += Measure-Help $full
    }
    [pscustomobject] @{
        Exe            = $full
        SizeMB         = [math]::Round($sizeMb, 1)
        FirstTrayMs    = [math]::Round($tray[0])
        WarmTrayMedMs  = [math]::Round((Get-Median ($tray | Select-Object -Skip 1)))
        HelpMedMs      = [math]::Round((Get-Median $help))
        TrayAllMs      = ($tray | ForEach-Object { [math]::Round($_) }) -join ' '
    }
}

$rows | Format-List | Out-String | Write-Output

if ($env:GITHUB_STEP_SUMMARY) {
    $lines = @('### Start time (#52 step 4, temporary)', '', '| exe | MB | first tray ready ms | warm tray median ms | --help median ms |', '|---|---|---|---|---|')
    $lines += $rows | ForEach-Object { '| {0} | {1} | {2} | {3} | {4} |' -f $_.Exe, $_.SizeMB, $_.FirstTrayMs, $_.WarmTrayMedMs, $_.HelpMedMs }
    Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Value $lines
}
exit 0
