<#
.SYNOPSIS
Tests tools/check-runtime-patch.ps1 without a release and without the network (#171).

.DESCRIPTION
Runs the check once per table row against a small stand-in for the exe and a made-up release
metadata file, and compares the exit code and the message. With -Exe it also runs against a really
published exe: once with metadata whose newest security release is the bundled version (must pass)
and once with one patch more (must fail). That proves the version is still found in a real bundle.

Exit codes: 0 every row matches, 1 at least one does not.

.EXAMPLE
pwsh -File tools/test-runtime-patch.ps1 -Exe dist/speaker-buddy.exe
#>
param(
    [string] $Exe
)

$ErrorActionPreference = 'Stop'

$check = Join-Path $PSScriptRoot 'check-runtime-patch.ps1'
$dir = Join-Path ([System.IO.Path]::GetTempPath()) "runtime-patch-$([guid]::NewGuid())"
$null = New-Item -ItemType Directory -Path $dir
$script:failures = 0
$script:count = 0

function New-Release([string] $Version, $Security) {
    @{ 'release-version' = $Version; security = $Security; runtime = @{ version = $Version } }
}

function New-Metadata([object[]] $Releases, [string] $Channel = '10.0', [string] $Phase = 'active', [string] $Latest) {
    # As in the real file: the first release is the newest
    if (-not $Latest -and $Releases) {
        $Latest = $Releases[0].runtime.version
    }
    @{ 'channel-version' = $Channel; 'support-phase' = $Phase; 'latest-runtime' = $Latest; releases = $Releases } | ConvertTo-Json -Depth 5
}

function New-FakeExe([string] $Core, [string] $Desktop) {
    $file = Join-Path $dir 'fake.exe'
    $text = 'MZ {"runtimepack.Microsoft.NETCore.App.Runtime.win-x64/' + $Core + '": {}'
    if ($Desktop) {
        $text += ', "runtimepack.Microsoft.WindowsDesktop.App.Runtime.win-x64/' + $Desktop + '": {}'
    }
    Set-Content -LiteralPath $file -Value ($text + '}')
    $file
}

function Test-Row([string] $Name, [string] $File, [string] $Json, [int] $Exit, [string] $Text) {
    $script:count++
    $metadata = Join-Path $dir 'releases.json'
    Set-Content -LiteralPath $metadata -Value $Json
    $output = (& $check -Exe $File -MetadataFile $metadata) -join [string][char]10
    $actual = $LASTEXITCODE
    if ($actual -eq $Exit -and $output.Contains($Text)) {
        Write-Output "ok   $Name"
    } else {
        $script:failures++
        # Without the leading colons, or the runner would show an expected error as an annotation
        Write-Output "FAIL $Name -> exit $actual, expected $Exit with ""$Text"""
        Write-Output ($output -replace '::error::', 'error: ')
    }
}

try {
    $current = New-FakeExe '10.0.9' '10.0.9'
    $old = 'security release 10.0.10 is out'
    $ok = 'no newer security release'
    # 10.0.10 after 10.0.9: a comparison as text would get this wrong
    Test-Row 'bundled version is the security release' $current (New-Metadata @((New-Release '10.0.9' $true), (New-Release '10.0.8' $true))) 0 $ok
    Test-Row 'newer security release' $current (New-Metadata @((New-Release '10.0.10' $true), (New-Release '10.0.9' $true))) 1 $old
    Test-Row 'newer release without security fixes' $current (New-Metadata @((New-Release '10.0.10' $false), (New-Release '10.0.9' $true))) 0 $ok
    Test-Row 'security release behind a newer plain one' $current (New-Metadata @((New-Release '10.0.11' $false), (New-Release '10.0.10' $true))) 1 $old
    Test-Row 'metadata older than the exe' $current (New-Metadata @((New-Release '10.0.8' $true))) 2 'stale or incomplete'
    Test-Row 'newest release missing in the list' $current (New-Metadata @((New-Release '10.0.9' $true)) -Latest '10.0.10') 2 'stale or incomplete'
    Test-Row 'previews are ignored' $current (New-Metadata @((New-Release '10.0.9' $true), (New-Release '10.0.0-rc.2.25502.107' $true))) 0 $ok
    Test-Row 'end of support' $current (New-Metadata @((New-Release '10.0.9' $true)) -Phase 'eol') 1 'out of support'
    Test-Row 'support phase missing' $current (New-Metadata @((New-Release '10.0.9' $true)) -Phase '') 2 'unknown support phase'
    Test-Row 'other channel' $current (New-Metadata @((New-Release '9.0.9' $true)) -Channel '9.0') 2 'expected 10.0'
    Test-Row 'no releases' $current (New-Metadata @()) 2 'no security release'
    Test-Row 'security mark missing' $current (New-Metadata @((New-Release '10.0.10' $null), (New-Release '10.0.9' $true))) 2 'no usable security mark'
    Test-Row 'metadata is not JSON' $current '<html>maintenance</html>' 2 'not checked'

    Test-Row 'only the desktop pack is old' (New-FakeExe '10.0.10' '10.0.9') (New-Metadata @((New-Release '10.0.10' $true))) 1 $old
    Test-Row 'desktop pack missing' (New-FakeExe '10.0.9' '') (New-Metadata @((New-Release '10.0.9' $true))) 2 'expected one stable version'

    if ($Exe) {
        $content = [System.Text.Encoding]::Latin1.GetString([System.IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $Exe).ProviderPath))
        $match = [regex]::Match($content, 'runtimepack\.Microsoft\.NETCore\.App\.Runtime\.win-x64/(\d+)\.(\d+)\.(\d+)')
        if (-not $match.Success) {
            throw "no runtime pack version in $Exe"
        }
        $channel = "$($match.Groups[1].Value).$($match.Groups[2].Value)"
        $patch = [int] $match.Groups[3].Value
        Test-Row "published exe, $channel.$patch is newest" $Exe (New-Metadata @((New-Release "$channel.$patch" $true)) -Channel $channel) 0 $ok
        Test-Row "published exe, $channel.$($patch + 1) is out" $Exe (New-Metadata @((New-Release "$channel.$($patch + 1)" $true)) -Channel $channel) 1 "security release $channel.$($patch + 1) is out"
    }
}
finally {
    Remove-Item -LiteralPath $dir -Recurse -Force
}

if ($script:failures -gt 0) {
    Write-Output "::error::$($script:failures) of $($script:count) runtime patch rows failed"
    exit 1
}
Write-Output "$($script:count) runtime patch rows match"
# Explicit: the last row leaves a non-zero $LASTEXITCODE, as in check-version-map.ps1
exit 0
