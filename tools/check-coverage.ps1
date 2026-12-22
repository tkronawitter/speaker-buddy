<#
.SYNOPSIS
Fails when the line coverage of one part of the code is below a floor (#53).

.DESCRIPTION
Reads one Cobertura report, as coverlet and gcovr write it, and compares the share of covered lines
with -Minimum. The comparison is exact: 86.96 % does not pass as 87 %. Below the floor it lists the
files with uncovered lines and their line numbers.

Only code of the named project counts (-Project), so lines that another CI job tests do not look like
a gap. Generated files (below obj/) never count. A line counts once, however often the report names
it, and is covered when any entry has a hit.

-MinimumLines guards against a report that lost most of its files and passes with the rest.

Exit codes: 0 at or above the floor, 1 below it, 2 the report is missing, not unique, unreadable or
too small.

.EXAMPLE
pwsh -File tools/check-coverage.ps1 -Part laptop-core -Report 'laptop/TestResults/*/coverage.cobertura.xml' -Project SpeakerBuddy.Core -Minimum 95 -MinimumLines 1000
#>
param(
    # The name in the messages
    [Parameter(Mandatory)] [string] $Part,
    # Path of the report; wildcards allowed (coverlet writes into a folder with a random name), but it
    # must match exactly one file
    [Parameter(Mandatory)] [string] $Report,
    # Cobertura package that counts; without it every package in the report does
    [string] $Project,
    # Percent
    [Parameter(Mandatory)] [ValidateRange(1, 100)] [int] $Minimum,
    [Parameter(Mandatory)] [ValidateRange(1, [int]::MaxValue)] [int] $MinimumLines
)

$ErrorActionPreference = 'Stop'

function Stop-Unusable([string] $Reason) {
    Write-Output "::error::${Part}: no usable coverage report: $Reason"
    exit 2
}

# 3, 4, 5, 9 -> 3-5, 9
function Format-Ranges([int[]] $Numbers) {
    $ranges = [System.Collections.Generic.List[string]]::new()
    $from = $to = $Numbers[0]
    foreach ($number in @($Numbers | Select-Object -Skip 1) + [int]::MaxValue) {
        if ($number -eq $to + 1) {
            $to = $number
            continue
        }
        $ranges.Add($(if ($from -eq $to) { "$from" } else { "$from-$to" }))
        $from = $to = $number
    }
    $ranges -join ', '
}

$found = @(Get-ChildItem -Path $Report -File -ErrorAction SilentlyContinue)
if ($found.Count -ne 1) {
    Stop-Unusable "$($found.Count) files match $Report, expected 1"
}

# gcovr writes a DOCTYPE with a web address: ignored, and nothing outside the file is ever loaded
$settings = [System.Xml.XmlReaderSettings]::new()
$settings.DtdProcessing = [System.Xml.DtdProcessing]::Ignore
$settings.XmlResolver = $null

$files = @{}
try {
    $document = [System.Xml.XmlDocument]::new()
    $document.XmlResolver = $null
    $reader = [System.Xml.XmlReader]::Create($found[0].FullName, $settings)
    try {
        $document.Load($reader)
    } finally {
        $reader.Dispose()
    }

    foreach ($package in $document.SelectNodes('/coverage/packages/package')) {
        if ($Project -and $package.GetAttribute('name') -cne $Project) {
            continue
        }
        foreach ($class in $package.SelectNodes('classes/class')) {
            $file = $class.GetAttribute('filename').Replace('\', '/')
            if ($file -match '(^|/)obj/') {
                continue
            }
            if (-not $files.ContainsKey($file)) {
                $files[$file] = @{}
            }
            $lines = $files[$file]
            foreach ($line in $class.SelectNodes('lines/line')) {
                $number = [int] $line.GetAttribute('number')
                $lines[$number] = $lines[$number] -or [long] $line.GetAttribute('hits') -gt 0
            }
        }
    }
} catch {
    Stop-Unusable "$($found[0].FullName): $($_.Exception.Message)"
}

$valid = 0
$covered = 0
$gaps = foreach ($file in $files.Keys) {
    $lines = $files[$file]
    $missing = @($lines.Keys | Where-Object { -not $lines[$_] } | Sort-Object)
    $valid += $lines.Count
    $covered += $lines.Count - $missing.Count
    if ($missing.Count -gt 0) {
        [pscustomobject]@{ File = $file; Missing = $missing }
    }
}

$scope = if ($Project) { " of $Project" } else { '' }
if ($valid -lt $MinimumLines) {
    Stop-Unusable "it has $valid lines$scope, expected at least $MinimumLines; did a filter or the project name change?"
}

# Cut, not rounded, so the text never shows a value the comparison does not see
$percent = ([math]::Floor($covered * 10000 / $valid) / 100).ToString('0.00', [cultureinfo]::InvariantCulture)
Write-Output "${Part}: $percent % of the lines$scope are covered ($covered of $valid), the floor is $Minimum %"

$needed = [int] [math]::Ceiling($Minimum * $valid / 100) - $covered
if ($needed -le 0) {
    exit 0
}

Write-Output 'Uncovered lines per file:'
foreach ($gap in $gaps | Sort-Object { -$_.Missing.Count }, File) {
    Write-Output "  $($gap.File): $($gap.Missing.Count) ($(Format-Ranges $gap.Missing))"
}
Write-Output ("::error::${Part}: only $percent % of the lines$scope are covered ($covered of $valid), the floor is " +
    "$Minimum %: $needed more covered lines needed. The uncovered lines are in the log of this step.")
exit 1
