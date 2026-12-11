<#
.SYNOPSIS
Checks the mapping from git describe to the numeric file version of speaker-buddy.exe (#52).

.DESCRIPTION
Runs the MSBuild target SetVersionFromGit of the App project once per table row, with
GitDescribeOverride in place of the git call, and compares the FileVersion it sets. Rows marked as
failing must make the target fail. The installer relies on the order: every pre-release below its
final, every release above the one before.

Exit codes: 0 every row matches, 1 at least one does not.

.EXAMPLE
pwsh -File tools/check-version-map.ps1
#>

$ErrorActionPreference = 'Stop'

$project = Join-Path $PSScriptRoot '..\laptop\src\SpeakerBuddy.App\SpeakerBuddy.App.csproj'

# Input, then the expected file version, or $null and the error text when the target must fail
$rows = @(
    @('v0.3.0', '0.3.0.40000'),
    @('v0.3.0-alpha1', '0.3.0.10100'),
    @('v0.3.0-alpha.1', '0.3.0.10100'),
    @('v0.3.0-beta2', '0.3.0.20200'),
    @('v0.3.0-beta.2', '0.3.0.20200'),
    @('v0.3.0-rc1', '0.3.0.30100'),
    @('v0.3.0-rc.1', '0.3.0.30100'),
    @('v0.3.0-rc99', '0.3.0.39900'),
    @('v0.2.0-3-gabc1234', '0.2.0.40003'),
    @('v0.2.0-3-gabc1234-dirty', '0.2.0.40003'),
    @('v0.2.0-30000-gabc1234', '0.2.0.65535'),
    @('v0.3.0-rc1-5-gabc1234', '0.3.0.30105'),
    @('v0.3.0-rc99-500-gabc1234', '0.3.0.39999'),
    @('v0.3.0-dirty', '0.3.0.40000'),
    @('v1.12.65535', '1.12.65535.40000'),
    @('abc1234', '0.0.0.0'),
    @('abc1234-dirty', '0.0.0.0'),
    @('unknown', '0.0.0.0'),
    @('v0.3', '0.0.0.0'),
    @('v0.3.0-rc100', $null, 'pre-release number must be at most 99'),
    @('v65536.0.0', $null, 'must be at most 65535'),
    @('v99999999999.0.0', $null, 'must be at most 65535')
)

# Run from the repo root so the SDK pinned in global.json applies
Push-Location (Join-Path $PSScriptRoot '..')
$failures = 0
try {
    foreach ($row in $rows) {
        $describe, $expected, $errorText = $row
        $output = & dotnet msbuild $project -nologo -target:SetVersionFromGit "-p:GitDescribeOverride=$describe" -getProperty:FileVersion 2>&1
        $exit = $LASTEXITCODE
        $actual = ($output | Select-Object -Last 1).ToString().Trim()
        if ($null -eq $expected) {
            # The intended error, not any failure (a broken project would fail too)
            $text = ($output | ForEach-Object { $_.ToString() }) -join [string][char]10
            if ($exit -ne 0 -and $text.Contains($errorText)) {
                Write-Output "ok   $describe -> failed with ""$errorText"""
            } else {
                Write-Output "FAIL $describe -> exit $exit, expected a failure with ""$errorText"""
                $output | ForEach-Object { Write-Output "     $_" }
                $failures++
            }
        } elseif ($exit -ne 0 -or $actual -ne $expected) {
            Write-Output "FAIL $describe -> $actual (exit $exit), expected $expected"
            $output | ForEach-Object { Write-Output "     $_" }
            $failures++
        } else {
            Write-Output "ok   $describe -> $actual"
        }
    }
}
finally {
    Pop-Location
}

if ($failures -gt 0) {
    Write-Output "::error::$failures of $($rows.Count) version mapping rows failed"
    exit 1
}
Write-Output "$($rows.Count) version mapping rows match"
# Explicit: the rows that must fail leave a non-zero $LASTEXITCODE, which a caller that runs the
# script with -Command (the GitHub Actions pwsh shell) would otherwise return
exit 0
