<#
.SYNOPSIS
Smoke test of the setup on a GitHub-hosted runner (#52): install, upgrade, downgrade, refusals.

.DESCRIPTION
Installs setup A with its default folder, checks the files, the uninstall entry in HKCU and the
shortcuts, upgrades to setup B (another exe) and checks that the data folder survives, installs A
back over B (a downgrade, allowed after a warning), checks that an install folder inside the data
folder is refused, also when it comes from the previous install's registry value, and uninstalls.

The test uses the real uninstall entry and the real data folder %LOCALAPPDATA%\speaker-buddy, so it
runs only with -AllowDestructive on a GitHub-hosted runner, and only when that folder is empty or
missing.

Exit codes: 0 all checks pass, 1 a check failed, 2 refused to run.

.EXAMPLE
pwsh -File tools/test-installer.ps1 -SetupA dist/a/speaker-buddy-setup-x.exe -ExeA dist/a/speaker-buddy.exe `
    -SetupB dist/b/speaker-buddy-setup-y.exe -ExeB dist/b/speaker-buddy.exe -Logs dist/installer-logs -AllowDestructive
#>
param(
    [Parameter(Mandatory)] [string] $SetupA,
    [Parameter(Mandatory)] [string] $ExeA,
    [Parameter(Mandatory)] [string] $SetupB,
    [Parameter(Mandatory)] [string] $ExeB,
    [Parameter(Mandatory)] [string] $Logs,
    [switch] $AllowDestructive
)

$ErrorActionPreference = 'Stop'

# Absolute: the setup and the uninstaller run from temp copies with another working folder
function Get-FullPath([string] $Path) { $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path) }
$SetupA = Get-FullPath $SetupA
$ExeA = Get-FullPath $ExeA
$SetupB = Get-FullPath $SetupB
$ExeB = Get-FullPath $ExeB
$Logs = Get-FullPath $Logs

$AppId = '{E01F6DE9-E6B9-4CEC-A317-68E8A0E80A09}'
$UninstallKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\${AppId}_is1"
$DataDir = Join-Path $env:LOCALAPPDATA 'speaker-buddy'
$DefaultApp = Join-Path $env:LOCALAPPDATA 'Programs\Speaker Buddy'
$StartMenu = Join-Path ([Environment]::GetFolderPath('Programs')) 'Speaker Buddy.lnk'
$StartMenuNoAuto = Join-Path ([Environment]::GetFolderPath('Programs')) 'Speaker Buddy (no auto-start).lnk'

if (-not $AllowDestructive -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    Write-Output '::error::refused: this test writes the real uninstall entry and deletes the real data folder; it runs only with -AllowDestructive on a GitHub-hosted runner'
    exit 2
}
if ((Test-Path -LiteralPath $DataDir) -and (Get-ChildItem -LiteralPath $DataDir -Force -Recurse | Select-Object -First 1)) {
    Write-Output "::error::refused: $DataDir is not empty"
    exit 2
}
if (Test-Path -LiteralPath $UninstallKey) {
    Write-Output "::error::refused: Speaker Buddy is already installed ($UninstallKey)"
    exit 2
}

New-Item -ItemType Directory -Force -Path $Logs | Out-Null
$script:failures = 0
$script:run = 0

function Test-Check([bool] $Condition, [string] $What) {
    if ($Condition) {
        Write-Output "ok   $What"
    } else {
        Write-Output "FAIL $What"
        $script:failures++
    }
}

# Runs a setup or uninstaller silently with its own log file ($script:lastLog); returns the exit
# code, or -1 when it did not end within 5 minutes (then it is killed, so the job cannot hang)
function Invoke-Silent([string] $File, [string[]] $Arguments, [string] $Name) {
    $script:run++
    $log = Join-Path $Logs ('{0:D2}-{1}.log' -f $script:run, $Name)
    $script:lastLog = $log
    $all = @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/LOG=`"$log`"") + $Arguments
    $process = Start-Process -FilePath $File -ArgumentList $all -PassThru
    if (-not $process.WaitForExit(300000)) {
        $process.Kill()
        Write-Host "     $Name did not end within 5 minutes, killed"
        return -1
    }
    Write-Host "     $Name exit code $($process.ExitCode), log $log"
    return $process.ExitCode
}

function Test-LogContains([string] $Text) {
    (Test-Path -LiteralPath $script:lastLog) -and (Get-Content -LiteralPath $script:lastLog -Raw).Contains($Text)
}

# What the installer's directory guard must say before it copies anything
$Refused = 'PrepareToInstall failed: Speaker Buddy cannot be installed to'

function Hash([string] $Path) {
    (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
}

function Get-ShortcutTarget([string] $Path) {
    (New-Object -ComObject WScript.Shell).CreateShortcut($Path).TargetPath
}

# Polls until the condition holds or the time is up; the uninstaller runs on from a temp copy
function Wait-Until([scriptblock] $Condition, [int] $Seconds = 30) {
    $deadline = (Get-Date).AddSeconds($Seconds)
    while ((Get-Date) -lt $deadline) {
        if (& $Condition) {
            return $true
        }
        Start-Sleep -Milliseconds 500
    }
    return [bool] (& $Condition)
}

# 1. Install A with the default folder
$code = Invoke-Silent $SetupA @() 'install-a'
$exe = Join-Path $DefaultApp 'speaker-buddy.exe'
Test-Check ($code -eq 0) 'install A exits 0'
# The guard's normalised paths (long form, lower case): proves the path expansion works
$guardLine = 'Install folder ' + ($DefaultApp + '\').ToLowerInvariant() + ', data folder ' + ($DataDir + '\').ToLowerInvariant()
Test-Check (Test-LogContains $guardLine) "the setup log has: $guardLine"
Test-Check (Test-Path -LiteralPath $exe) "installed to the default folder $DefaultApp"
Test-Check (Test-Path -LiteralPath (Join-Path $DefaultApp 'unins000.exe')) 'the uninstaller is there'
Test-Check ((Test-Path -LiteralPath $exe) -and (Hash $exe) -eq (Hash $ExeA)) 'the installed exe is exe A'
$entry = Get-ItemProperty -LiteralPath $UninstallKey -ErrorAction SilentlyContinue
Test-Check ($null -ne $entry -and $entry.DisplayName -eq 'Speaker Buddy') 'HKCU uninstall entry with DisplayName'
Test-Check ($null -ne $entry -and $entry.DisplayVersion -eq ((Get-Item -LiteralPath $ExeA).VersionInfo.ProductVersion -replace '^v', '')) 'DisplayVersion is the version of A'
Test-Check ($null -ne $entry -and $entry.UninstallString) 'UninstallString is set'
Test-Check ((Test-Path -LiteralPath $StartMenu) -and (Get-ShortcutTarget $StartMenu) -eq $exe) 'Start menu shortcut points at the installed exe'
Test-Check (Test-Path -LiteralPath $StartMenuNoAuto) 'Start menu shortcut with --no-auto-start'
$help = Start-Process -FilePath $exe -ArgumentList '--help' -Wait -PassThru -WindowStyle Hidden
Test-Check ($help.ExitCode -eq 0) 'the installed exe runs (--help exits 0)'

# 2. Upgrade to B: the exe changes, the data folder stays
$marker = Join-Path $DataDir 'logs\marker.txt'
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $marker) | Out-Null
Set-Content -LiteralPath $marker -Value 'kept across upgrades'
$code = Invoke-Silent $SetupB @() 'upgrade-b'
Test-Check ($code -eq 0) 'upgrade to B exits 0'
Test-Check ((Hash $exe) -eq (Hash $ExeB)) 'after the upgrade the installed exe is exe B'
$entry = Get-ItemProperty -LiteralPath $UninstallKey
Test-Check ($entry.DisplayVersion -eq ((Get-Item -LiteralPath $ExeB).VersionInfo.ProductVersion -replace '^v', '')) 'DisplayVersion is the version of B (without the v)'
Test-Check (Test-Path -LiteralPath $marker) 'the data folder survives the upgrade'

# 3. Downgrade to A: allowed after a warning that silent mode answers with yes
$code = Invoke-Silent $SetupA @() 'downgrade-a'
Test-Check ($code -eq 0) 'downgrade to A exits 0'
Test-Check ((Hash $exe) -eq (Hash $ExeA)) 'after the downgrade the installed exe is exe A'
Test-Check (Test-LogContains 'Downgrade: installed') 'the downgrade was noticed (setup log)'
Test-Check (Test-Path -LiteralPath $marker) 'the data folder survives the downgrade'

# 4. Refusals: an install folder in the data folder, given on the command line or left in the
# registry by a previous install, is refused before anything is copied
$inside = Join-Path $DataDir 'app'
# The same folder in its 8.3 form, as far as the volume has short names (the data folder exists)
$short = (New-Object -ComObject Scripting.FileSystemObject).GetFolder($DataDir).ShortPath + '\app'
$cases = @(
    @($inside, 'inside the data folder'),
    @($env:LOCALAPPDATA, 'a folder that contains the data folder'),
    @($short, "the 8.3 form $short")
)
foreach ($case in $cases) {
    $dir, $what = $case
    $code = Invoke-Silent $SetupA @("/DIR=`"$dir`"") 'refuse-dir'
    Test-Check ($code -ne 0 -and (Test-LogContains $Refused)) "install to $what is refused by the guard (exit $code)"
    Test-Check (-not (Test-Path -LiteralPath (Join-Path $dir 'speaker-buddy.exe'))) "nothing was copied to $dir"
}
$previous = (Get-ItemProperty -LiteralPath $UninstallKey).'Inno Setup: App Path'
Set-ItemProperty -LiteralPath $UninstallKey -Name 'Inno Setup: App Path' -Value $inside
$code = Invoke-Silent $SetupA @() 'refuse-previous-dir'
Test-Check ($code -ne 0 -and (Test-LogContains $Refused)) "a previous install folder inside the data folder is refused by the guard (exit $code)"
Test-Check (-not (Test-Path -LiteralPath (Join-Path $inside 'speaker-buddy.exe'))) 'nothing was copied there either'
Set-ItemProperty -LiteralPath $UninstallKey -Name 'Inno Setup: App Path' -Value $previous

# 5. Uninstall (the full removal and the running-program cases come with plan step 3)
$uninstaller = Join-Path $DefaultApp 'unins000.exe'
$code = Invoke-Silent $uninstaller @() 'uninstall'
Test-Check ($code -eq 0) 'uninstall exits 0'
Test-Check (Wait-Until { -not (Test-Path -LiteralPath $exe) }) 'the program is removed'
Test-Check (Wait-Until { -not (Test-Path -LiteralPath $UninstallKey) }) 'the uninstall entry is removed'
Test-Check (Wait-Until { -not (Test-Path -LiteralPath $StartMenu) -and -not (Test-Path -LiteralPath $StartMenuNoAuto) }) 'the Start menu shortcuts are removed'

# Leave the runner as it was
Remove-Item -LiteralPath $DataDir -Recurse -Force -ErrorAction SilentlyContinue

if ($script:failures -gt 0) {
    Write-Output "::error::$script:failures installer checks failed"
    exit 1
}
Write-Output 'all installer checks passed'
exit 0
