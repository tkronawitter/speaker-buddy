<#
.SYNOPSIS
Smoke test of the setup on a GitHub-hosted runner (#52): install, upgrade, downgrade, refusals,
running copies, uninstall.

.DESCRIPTION
Installs setup A with its default folder, checks the files, the uninstall entry in HKCU and the
shortcuts, upgrades to setup B (another exe) and checks that the data folder survives, installs A
back over B (a downgrade, allowed after a warning), checks that an install folder in or around the
data folder is refused, also when it comes from the previous install's registry value. Then, with
a tray program running from the install folder and a copy running elsewhere: upgrade and uninstall
refuse without consent, an upgrade with /STOPRUNNING stops the tray program gently and starts it
again with its options, and an uninstall with /STOPRUNNING stops every copy and removes the
program, its entry, its shortcuts and the data folder. The downgrade warning and the question
about running copies are also shown once each and must have No as their default button.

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
    [string] $SetupB,
    [string] $ExeB,
    [Parameter(Mandatory)] [string] $Logs,
    [switch] $AllowDestructive,
    # Release check ("Check setup"): install A, check it, uninstall, check that everything is gone
    [switch] $Minimal
)

$ErrorActionPreference = 'Stop'

if (-not $Minimal -and (-not $SetupB -or -not $ExeB)) {
    Write-Output '::error::-SetupB and -ExeB are needed unless -Minimal is given'
    exit 2
}

# Absolute: the setup and the uninstaller run from temp copies with another working folder
function Get-FullPath([string] $Path) { $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path) }
$SetupA = Get-FullPath $SetupA
$ExeA = Get-FullPath $ExeA
if (-not $Minimal) {
    $SetupB = Get-FullPath $SetupB
    $ExeB = Get-FullPath $ExeB
}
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

# Message boxes of the setup and the uninstaller, read and answered through Win32 (#160)
Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
public static class SetupBoxes {
    delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr parent, EnumProc f, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, StringBuilder l);
    // Visible dialog windows (class #32770) of the given processes
    public static IntPtr[] Find(uint[] pids) {
        var found = new List<IntPtr>();
        EnumWindows((h, l) => {
            uint pid;
            GetWindowThreadProcessId(h, out pid);
            var cls = new StringBuilder(64);
            GetClassName(h, cls, 64);
            if (Array.IndexOf(pids, pid) >= 0 && cls.ToString() == "#32770" && IsWindowVisible(h)) found.Add(h);
            return true;
        }, IntPtr.Zero);
        return found.ToArray();
    }
    // The texts of the box's controls (WM_GETTEXT works across processes, GetWindowText does not)
    public static string Text(IntPtr box) {
        var text = new StringBuilder();
        EnumChildWindows(box, (h, l) => {
            var s = new StringBuilder(4096);
            SendMessage(h, 0x000D, (IntPtr)4096, s);
            text.Append(s.ToString()).Append(" | ");
            return true;
        }, IntPtr.Zero);
        return text.ToString();
    }
    // DM_GETDEFID: the default button, the one that has the focus when the box opens and that Enter presses
    public static int DefaultButton(IntPtr box) {
        long r = SendMessage(box, 0x0400, IntPtr.Zero, IntPtr.Zero).ToInt64();
        return (r >> 16) == 0x534B ? (int)(r & 0xFFFF) : 0;
    }
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern IntPtr GetDlgItem(IntPtr box, int id);
    // Answers the box with the button id, a stronger way on each attempt: a posted WM_COMMAND,
    // then a click on the button (BM_CLICK), then WM_CLOSE. Posted, not sent: a box that only
    // gets a sent message can sit in its message loop until some posted message wakes it.
    // Returns what was done, for the log
    public static string Press(IntPtr box, int id, int attempt) {
        if (attempt == 0) {
            PostMessage(box, 0x0111, (IntPtr)id, IntPtr.Zero);
            return "WM_COMMAND";
        }
        IntPtr button = GetDlgItem(box, id);
        if (attempt == 1 && button != IntPtr.Zero) {
            PostMessage(button, 0x00F5, IntPtr.Zero, IntPtr.Zero);
            return "BM_CLICK";
        }
        PostMessage(box, 0x0010, IntPtr.Zero, IntPtr.Zero);
        return "WM_CLOSE";
    }
}
'@
$ButtonNames = @{ 1 = 'OK'; 2 = 'Cancel'; 6 = 'Yes'; 7 = 'No' }

# The processes in $Processes (Win32_Process) that belong to the setup: the ones whose number is in
# $Known, and their children at any depth, which are added to $Known. Windows reuses process numbers
# and never updates a parent number, so a process left over from the build can name the setup as its
# parent; it gives itself away by having started before $Since. $Since is a little earlier than the
# setup's start, for rounded times. A process without a start time counts as the setup's
function Get-SetupProcess([object[]] $Processes, [System.Collections.Generic.HashSet[uint32]] $Known, [datetime] $Since) {
    $candidates = @($Processes | Where-Object { $null -eq $_.CreationDate -or $_.CreationDate -ge $Since })
    # Again until nothing is added: a grandchild can be listed before its parent
    do {
        $count = $Known.Count
        foreach ($p in $candidates) {
            if ($Known.Contains([uint32] $p.ParentProcessId)) { [void] $Known.Add([uint32] $p.ProcessId) }
        }
    } while ($Known.Count -gt $count)
    $candidates | Where-Object { $Known.Contains([uint32] $_.ProcessId) }
}

# Runs a setup or uninstaller with its message boxes shown (/VERYSILENT without
# /SUPPRESSMSGBOXES), waits for the box whose text contains $Expect, notes its default button and
# answers it with No. A box that follows (the "cancelled" message) is answered with its default
# button, never with Yes. Returns the default button's name ('' when the box never came) and the
# exit code; after 1 minute every process it started is ended, so the job cannot hang
function Invoke-Prompted([string] $File, [string[]] $Arguments, [string] $Name, [string] $Expect) {
    $script:run++
    $log = Join-Path $Logs ('{0:D2}-{1}.log' -f $script:run, $Name)
    $script:lastLog = $log
    $all = @('/VERYSILENT', '/NORESTART', "/LOG=`"$log`"") + $Arguments
    $process = Start-Process -FilePath $File -ArgumentList $all -PassThru
    $since = $process.StartTime.AddSeconds(-2)
    # The setup and the uninstaller each run on in a child process
    $known = [System.Collections.Generic.HashSet[uint32]]::new()
    [void] $known.Add([uint32] $process.Id)
    $default = ''
    # Each box is judged once; its answer (the button id) is repeated in a stronger way every
    # 3 seconds while the box is still there
    $answered = @{}
    $deadline = (Get-Date).AddMinutes(1)
    while ((Get-Date) -lt $deadline) {
        $procs = @(Get-CimInstance Win32_Process -Property ProcessId, ParentProcessId, Name, CreationDate)
        $alive = @(Get-SetupProcess $procs $known $since)
        if ($alive.Count -eq 0) { break }
        foreach ($box in [SetupBoxes]::Find([uint32[]] @($alive.ProcessId))) {
            $key = $box.ToInt64()
            $seen = $answered[$key]
            if ($seen) {
                if (((Get-Date) - $seen.At).TotalSeconds -ge 3) {
                    $how = [SetupBoxes]::Press($box, $seen.Answer, $seen.Attempt)
                    Write-Host "     $Name box still open, answered again with $how"
                    $seen.Attempt++
                    $seen.At = Get-Date
                }
                continue
            }
            $text = [SetupBoxes]::Text($box)
            $id = [SetupBoxes]::DefaultButton($box)
            if ($default -eq '' -and $text.Contains($Expect)) {
                $default = $ButtonNames[$id]
                Write-Host "     $Name box, default button $default"
                $answer = 7
            } elseif ($id -eq 6 -or $id -eq 0) {
                # Never Yes: that would stop the copies or downgrade, and the later sections
                # would test something else. A box without a default button gets Cancel
                Test-Check $false "$Name showed an unexpected box with default button '$($ButtonNames[$id])': $text" | Out-Host
                $answer = if ($id -eq 6) { 7 } else { 2 }
            } else {
                Write-Host "     $Name other box, answered with its default button: $text"
                $answer = $id
            }
            [void] [SetupBoxes]::Press($box, $answer, 0)
            $answered[$key] = @{ Answer = $answer; Attempt = 1; At = Get-Date }
        }
        Start-Sleep -Milliseconds 300
    }
    if ($alive.Count -gt 0) {
        foreach ($p in $alive) {
            $start = if ($p.CreationDate) { $p.CreationDate.ToString('HH:mm:ss.fff') } else { 'unknown' }
            Write-Host "     $Name still running: $($p.Name), process $($p.ProcessId), parent $($p.ParentProcessId), started $start"
        }
        $known | ForEach-Object { Stop-Process -Id $_ -Force -ErrorAction SilentlyContinue }
        Test-Check $false "$Name ended within 1 minute (it was killed)" | Out-Host
    }
    $process.WaitForExit()
    Write-Host "     $Name exit code $($process.ExitCode), log $log"
    return @{ Default = $default; Exit = $process.ExitCode }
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
Test-Check ($null -ne $entry -and -not [string]::IsNullOrWhiteSpace($entry.Publisher)) 'Publisher is set (#160)'
Test-Check ($null -ne $entry -and $entry.UninstallString) 'UninstallString is set'
Test-Check ((Test-Path -LiteralPath $StartMenu) -and (Get-ShortcutTarget $StartMenu) -eq $exe) 'Start menu shortcut points at the installed exe'
Test-Check (Test-Path -LiteralPath $StartMenuNoAuto) 'Start menu shortcut with --no-auto-start'
$help = Start-Process -FilePath $exe -ArgumentList '--help' -Wait -PassThru -WindowStyle Hidden
Test-Check ($help.ExitCode -eq 0) 'the installed exe runs (--help exits 0)'

if ($Minimal) {
    # Release check: the installed exe is the released exe (above), and the uninstall leaves nothing
    $marker = Join-Path $DataDir 'logs\marker.txt'
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $marker) | Out-Null
    Set-Content -LiteralPath $marker -Value 'removed by the uninstaller'
    $code = Invoke-Silent (Join-Path $DefaultApp 'unins000.exe') @() 'uninstall'
    Test-Check ($code -eq 0) 'uninstall exits 0'
    Test-Check (Wait-Until { -not (Test-Path -LiteralPath $DefaultApp) } 60) "the program folder $DefaultApp is removed"
    Test-Check (Wait-Until { -not (Test-Path -LiteralPath $UninstallKey) }) 'the uninstall entry is removed'
    Test-Check (Wait-Until { -not (Test-Path -LiteralPath $DataDir) }) "the data folder $DataDir is removed"
    Test-Check (-not (Test-Path -LiteralPath $StartMenu) -and -not (Test-Path -LiteralPath $StartMenuNoAuto)) 'the Start menu shortcuts are removed'
    if ($script:failures -gt 0) {
        Write-Output "::error::$script:failures setup checks failed"
        exit 1
    }
    Write-Output 'all setup checks passed'
    exit 0
}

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

# Which processes the prompted runs below wait for, shown with a made-up list; the setup is number 100
$start = [datetime]::new(2026, 1, 1, 12, 0, 0)
$list = @(
    # A grandchild, listed before its parent
    [pscustomobject]@{ ProcessId = 102; ParentProcessId = 101; Name = 'grandchild'; CreationDate = $start.AddSeconds(1) }
    [pscustomobject]@{ ProcessId = 101; ParentProcessId = 100; Name = 'child'; CreationDate = $start }
    [pscustomobject]@{ ProcessId = 100; ParentProcessId = 9; Name = 'setup'; CreationDate = $start }
    [pscustomobject]@{ ProcessId = 103; ParentProcessId = 100; Name = 'no start time'; CreationDate = $null }
    # Left over from the build: its real parent had the number 100 before the setup
    [pscustomobject]@{ ProcessId = 50; ParentProcessId = 100; Name = 'leftover'; CreationDate = $start.AddMinutes(-3) }
    [pscustomobject]@{ ProcessId = 60; ParentProcessId = 9; Name = 'unrelated'; CreationDate = $start.AddSeconds(1) }
)
foreach ($case in @(
        @{ Since = $start; Expect = 'child, grandchild, no start time, setup'; What = 'a leftover with the same parent number is not waited for' }
        # Without the start time the leftover counts too: the list does show the fault
        @{ Since = [datetime]::MinValue; Expect = 'child, grandchild, leftover, no start time, setup'; What = 'only its start time tells the leftover apart' })) {
    $known = [System.Collections.Generic.HashSet[uint32]]::new()
    [void] $known.Add([uint32] 100)
    $found = @((Get-SetupProcess $list $known $case.Since).Name | Sort-Object) -join ', '
    Test-Check ($found -eq $case.Expect) "$($case.What) (found $found)"
}

# 3. Downgrade to A: allowed after a warning that silent mode answers with yes. Shown, the
# warning has No as its default button, and No keeps B (#160)
$prompted = Invoke-Prompted $SetupA @() 'downgrade-prompt' 'No keeps the newer version'
Test-Check ($prompted.Default -eq 'No') "the downgrade warning has No as its default button (found '$($prompted.Default)')"
Test-Check ($prompted.Exit -ne 0 -and (Test-LogContains 'the installed newer version stays')) "No to the downgrade cancels the setup (exit $($prompted.Exit))"
Test-Check ((Hash $exe) -eq (Hash $ExeB)) 'after No the installed exe is still exe B'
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

# 5. Running copies: a tray program from the install folder with options, and a copy elsewhere
# that holds no stop signal (a console --demo on a port that does not exist keeps retrying)
function Get-Copies {
    @(Get-CimInstance Win32_Process -Filter "Name = 'speaker-buddy.exe'")
}
function Test-StopSignal {
    $handle = $null
    $found = [System.Threading.EventWaitHandle]::TryOpenExisting('Local\SpeakerBuddy-Stop', [ref] $handle)
    if ($found) { $handle.Dispose() }
    return $found
}
function Get-AppLog {
    $file = Join-Path $DataDir ('logs\speaker-buddy-{0:yyyy-MM-dd}.log' -f (Get-Date))
    if (Test-Path -LiteralPath $file) { [string] (Get-Content -LiteralPath $file -Raw) } else { '' }
}

$elsewhere = Join-Path ([System.IO.Path]::GetTempPath()) 'speaker-buddy-elsewhere\speaker-buddy.exe'
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $elsewhere) | Out-Null
Copy-Item -LiteralPath $ExeA -Destination $elsewhere -Force
$tray = Start-Process -FilePath $exe -ArgumentList '--no-auto-start', '--length', '45' -PassThru
$other = Start-Process -FilePath $elsewhere -ArgumentList '--demo', '--port', 'COM250' -PassThru -WindowStyle Hidden
$trayUp = Wait-Until { Test-StopSignal } 20
Test-Check $trayUp 'the tray program runs and holds the stop signal'
Start-Sleep -Seconds 2
Test-Check (-not $other.HasExited) 'the copy elsewhere runs'
if (-not $trayUp -or $other.HasExited) {
    # Without both copies the sections below would test something else; say why and stop
    Write-Output 'running copies:'
    Get-Copies | ForEach-Object { Write-Output "     $($_.ProcessId) $($_.CommandLine)" }
    Write-Output 'app log:'
    Write-Output (Get-AppLog)
    Get-Copies | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
    Write-Output "::error::the running copies for the stop tests did not start on this runner"
    exit 1
}

# 6. Without consent nothing changes: the upgrade and the uninstall both refuse
$code = Invoke-Silent $SetupB @() 'upgrade-refused'
Test-Check ($code -ne 0 -and (Test-LogContains 'Not agreed to stop the running copies')) "the upgrade without consent is refused (exit $code)"
Test-Check (-not $tray.HasExited -and -not $other.HasExited) 'both copies still run after the refused upgrade'
Test-Check ((Hash $exe) -eq (Hash $ExeA)) 'the installed exe is still exe A'
$uninstaller = Join-Path $DefaultApp 'unins000.exe'
$code = Invoke-Silent $uninstaller @() 'uninstall-refused'
# The uninstaller goes on from a temp copy, so its exit code says little: the log decides
Test-Check (Wait-Until { Test-LogContains 'Not agreed to stop the running copies' } 30) "the uninstall without consent is refused (exit $code)"
Start-Sleep -Seconds 2
Test-Check (-not $tray.HasExited -and -not $other.HasExited) 'both copies still run after the refused uninstall'
Test-Check ((Test-Path -LiteralPath $exe) -and (Test-Path -LiteralPath $UninstallKey) -and (Test-Path -LiteralPath $marker)) 'program, entry and data are untouched'

# Shown, the "Speaker Buddy is running" question has No as its default button, in the setup and
# in the uninstaller, and No changes nothing (#160)
$prompted = Invoke-Prompted $SetupB @() 'upgrade-prompt' 'Stop it and continue?'
Test-Check ($prompted.Default -eq 'No') "the setup's running question has No as its default button (found '$($prompted.Default)')"
Test-Check ($prompted.Exit -ne 0 -and (Test-LogContains 'Not agreed to stop the running copies')) "No in the setup refuses the upgrade (exit $($prompted.Exit))"
$prompted = Invoke-Prompted $uninstaller @() 'uninstall-prompt' 'Stop it and uninstall?'
Test-Check ($prompted.Default -eq 'No') "the uninstaller's running question has No as its default button (found '$($prompted.Default)')"
Test-Check (Wait-Until { Test-LogContains 'Not agreed to stop the running copies' } 30) 'No in the uninstaller refuses the uninstall'
Start-Sleep -Seconds 2
Test-Check (-not $tray.HasExited -and -not $other.HasExited) 'both copies still run after both answers No'
Test-Check ((Hash $exe) -eq (Hash $ExeA) -and (Test-Path -LiteralPath $UninstallKey) -and (Test-Path -LiteralPath $marker)) 'exe A, entry and data are untouched after both answers No'

# 7. Upgrade with consent: the tray program stops through the signal (no forced end), the copy
# elsewhere is left running, and the tray program comes back with its options, not with those of a
# second start whose "already running" message is still open: the setup closes that message
$second = Start-Process -FilePath $exe -PassThru
$messageUp = Wait-Until { (Get-Process -Id $second.Id -ErrorAction SilentlyContinue).MainWindowTitle -eq 'Speaker Buddy is already running' } 30
Test-Check $messageUp 'a second start shows the "already running" message'
$code = Invoke-Silent $SetupB @('/STOPRUNNING') 'upgrade-stop'
Test-Check ($code -eq 0) 'the upgrade with /STOPRUNNING exits 0'
Test-Check (Test-LogContains 'Closed the message of a second start') 'the setup closed the message of the second start'
Test-Check ($second.HasExited) 'the second start has ended'
Test-Check ($tray.HasExited) 'the old tray program was stopped'
Test-Check ((Hash $exe) -eq (Hash $ExeB)) 'the installed exe is exe B'
Test-Check (-not $other.HasExited) 'the copy elsewhere is left running (only reported)'
$log = Get-AppLog
Test-Check ($log.Contains('stop requested from outside (installer or uninstaller)') -and $log.Contains('stopped, port released')) 'the tray program stopped gently (app log)'
Test-Check (-not $log.Contains('stopped by the installer')) 'no forced end was needed'
Test-Check (Wait-Until { Get-Copies | Where-Object { $_.ExecutablePath -eq $exe -and $_.CommandLine -like '*--no-auto-start --length 45*' } } 20) 'the tray program was started again with its options'
Test-Check (Wait-Until { Test-StopSignal } 20) 'the restarted tray program holds the stop signal'
$restarted = Get-Copies | Where-Object { $_.ExecutablePath -eq $exe } | Select-Object -First 1

# 8. Uninstall with consent: every copy stops, the copy elsewhere by force (it has no stop
# signal), then the program, the entry, the shortcuts and the data folder go. A junction in the
# data folder goes, the folder it points to stays
$outside = Join-Path ([System.IO.Path]::GetTempPath()) 'speaker-buddy-junction-target'
New-Item -ItemType Directory -Force -Path $outside | Out-Null
Set-Content -LiteralPath (Join-Path $outside 'keep.txt') -Value 'outside the data folder'
New-Item -ItemType Junction -Path (Join-Path $DataDir 'logs\link') -Target $outside | Out-Null
$code = Invoke-Silent $uninstaller @('/STOPRUNNING') 'uninstall-stop'
Test-Check ($code -eq 0) 'the uninstall with /STOPRUNNING exits 0'
Test-Check (Wait-Until { (Get-Copies).Count -eq 0 } 60) 'no copy of the program runs any more'
Test-Check (Wait-Until { -not (Test-Path -LiteralPath $exe) } 60) 'the program is removed'
Test-Check (Wait-Until { -not (Test-Path -LiteralPath $UninstallKey) }) 'the uninstall entry is removed'
Test-Check (Wait-Until { -not (Test-Path -LiteralPath $StartMenu) -and -not (Test-Path -LiteralPath $StartMenuNoAuto) }) 'the Start menu shortcuts are removed'
Test-Check (Wait-Until { -not (Test-Path -LiteralPath $DataDir) }) "the data folder $DataDir is removed"
Start-Sleep -Seconds 5
Test-Check (-not (Test-Path -LiteralPath $DataDir)) 'the data folder stays removed'
Test-Check (Test-Path -LiteralPath (Join-Path $outside 'keep.txt')) 'the folder behind the junction is kept'
$uninstallLog = Get-ChildItem -LiteralPath $Logs -Filter '*uninstall-stop.log' | Select-Object -First 1
$uninstallText = if ($uninstallLog) { [string] (Get-Content -LiteralPath $uninstallLog.FullName -Raw) } else { '' }
Test-Check ($uninstallText.Contains("Forced end of process $($other.Id) ")) 'the copy elsewhere was ended by force (uninstall log)'
Test-Check ($null -ne $restarted -and -not $uninstallText.Contains("Forced end of process $($restarted.ProcessId) ")) 'the tray program was not ended by force'

# Leave the runner as it was
Get-Copies | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
Remove-Item -LiteralPath $DataDir -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item -LiteralPath (Split-Path -Parent $elsewhere), $outside -Recurse -Force -ErrorAction SilentlyContinue

if ($script:failures -gt 0) {
    Write-Output "::error::$script:failures installer checks failed"
    exit 1
}
Write-Output 'all installer checks passed'
exit 0
