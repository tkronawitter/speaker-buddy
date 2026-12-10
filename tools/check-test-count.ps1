<#
.SYNOPSIS
Fails when a test run executed fewer tests than a floor (#77).

.DESCRIPTION
Reads the counters of a .trx file that `dotnet test --logger "trx;LogFileName=..."` wrote, prints
how many tests ran, and exits 1 when that is below -Minimum. It guards against a test run that
discovers nothing and still passes: a test framework update (xunit v3), a runner or SDK change (for
example to Microsoft Testing Platform) or a wrong filter can make `dotnet test` report success with
0 tests.

Exit codes: 0 enough tests ran, 1 too few, 2 the file is missing or has no counters.

.EXAMPLE
pwsh -File tools/check-test-count.ps1 -Trx laptop/TestResults/core.trx -Minimum 480
#>
param(
    [Parameter(Mandatory)] [string] $Trx,
    [Parameter(Mandatory)] [int] $Minimum
)

$ErrorActionPreference = 'Stop'

if (-not (Test-Path -LiteralPath $Trx -PathType Leaf)) {
    Write-Output "::error::test results not found: $Trx"
    exit 2
}

[xml] $document = Get-Content -LiteralPath $Trx -Raw
$counters = $document.TestRun.ResultSummary.Counters
if ($null -eq $counters) {
    Write-Output "::error::no test counters in $Trx"
    exit 2
}

$executed = [int] $counters.executed
Write-Output "$executed tests ran (total $($counters.total), passed $($counters.passed), failed $($counters.failed)), minimum $Minimum ($Trx)"

if ($executed -lt $Minimum) {
    Write-Output "::error::only $executed tests ran in $Trx, expected at least $Minimum; did the test discovery break?"
    exit 1
}
