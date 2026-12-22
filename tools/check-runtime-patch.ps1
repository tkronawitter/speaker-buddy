<#
.SYNOPSIS
Fails when the .NET runtime inside speaker-buddy.exe is older than the newest .NET security patch (#171).

.DESCRIPTION
The self-contained exe carries the runtime packs of the SDK in global.json. They are no package
references, so neither the lock files (#50) nor the NuGet audit (#47) see them.

Reads the versions of both bundled runtime packs from the exe itself: the single-file bundle keeps
its deps.json uncompressed, also with EnableCompressionInSingleFile. Then reads Microsoft's release
metadata of the same major version and fails if a newer stable release is marked as a security
release. The mark covers the whole release, so it can also come from a fix in the SDK or ASP.NET.

It fails closed: when the metadata cannot be read, nothing is proven and the script exits 2. Re-run
the failed job once the server answers again. After exit 1, raise the SDK in global.json (the
Dependabot dotnet-sdk update does that), merge, and set a new tag.

Exit codes: 0 no newer security release, 1 the runtime is too old or no longer supported, 2 the
check could not be done.

.EXAMPLE
pwsh -File tools/check-runtime-patch.ps1 -Exe dist/speaker-buddy.exe
#>
param(
    [Parameter(Mandatory)] [string] $Exe,
    # A saved releases.json instead of the download, for tools/test-runtime-patch.ps1. Never for a release
    [string] $MetadataFile
)

$ErrorActionPreference = 'Stop'

function Stop-Unchecked([string] $Reason) {
    # One line: text from the metadata must not start a workflow command of its own
    Write-Output "::error::.NET runtime patch level not checked: $($Reason -replace '[\r\n]+', ' ')"
    exit 2
}

if (-not (Test-Path -LiteralPath $Exe -PathType Leaf)) {
    Stop-Unchecked "exe not found: $Exe"
}

# Latin-1 maps every byte to one character, so the text search sees the whole binary
$path = (Resolve-Path -LiteralPath $Exe).ProviderPath
$content = [System.Text.Encoding]::Latin1.GetString([System.IO.File]::ReadAllBytes($path))
$bundled = [ordered]@{}
foreach ($pack in 'Microsoft.NETCore.App.Runtime.win-x64', 'Microsoft.WindowsDesktop.App.Runtime.win-x64') {
    $pattern = '"runtimepack\.' + [regex]::Escape($pack) + '/([^"]{1,64})"'
    $found = @([regex]::Matches($content, $pattern) | ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique)
    if ($found.Count -ne 1 -or $found[0] -notmatch '^\d+\.\d+\.\d+$') {
        Stop-Unchecked "expected one stable version of $pack in $Exe, found '$($found -join ', ')'"
    }
    $bundled[$pack] = [version] $found[0]
}

$lowest = $bundled.Values | Sort-Object | Select-Object -First 1
$channel = "$($lowest.Major).$($lowest.Minor)"
$source = "https://builds.dotnet.microsoft.com/dotnet/release-metadata/$channel/releases.json"

try {
    if ($MetadataFile) {
        $source = $MetadataFile
        $json = Get-Content -LiteralPath $MetadataFile -Raw
    } else {
        # Own loop: -MaximumRetryCount is for HTTP status codes, not for a failed connection
        for ($attempt = 1; ; $attempt++) {
            try {
                $json = (Invoke-WebRequest -Uri $source -TimeoutSec 30).Content
                break
            } catch {
                if ($attempt -ge 4) { throw }
                Write-Output "attempt $attempt failed: $($_.Exception.Message)"
                Start-Sleep -Seconds (5 * $attempt)
            }
        }
    }
    $metadata = $json | ConvertFrom-Json

    # Every stable release must be readable: a changed format has to fail, not to look like "no patch"
    if ($metadata.'channel-version' -ne $channel) {
        throw "metadata is for channel '$($metadata.'channel-version')', expected $channel"
    }
    $stable = @($metadata.releases | Where-Object { $_.'release-version' -notlike '*-*' } | ForEach-Object {
            if ($_.security -isnot [bool] -or $_.runtime.version -notmatch '^\d+\.\d+\.\d+$') {
                throw "release '$($_.'release-version')' has no usable security mark or runtime version"
            }
            [pscustomobject]@{ Runtime = [version] $_.runtime.version; Security = $_.security }
        })
    $security = @($stable | Where-Object Security | Sort-Object Runtime -Descending)
    if ($security.Count -eq 0) {
        throw 'metadata lists no security release'
    }
    # An old or incomplete copy would hide a newer patch; Microsoft's CDN has served stale copies
    $highest = ($stable | Sort-Object Runtime -Descending)[0].Runtime
    if ("$highest" -ne $metadata.'latest-runtime' -or $highest -lt ($bundled.Values | Sort-Object -Descending)[0]) {
        throw "metadata is stale or incomplete: newest release $highest, latest-runtime '$($metadata.'latest-runtime')'"
    }
    if ($metadata.'support-phase' -notin 'active', 'maintenance', 'eol') {
        throw "unknown support phase '$($metadata.'support-phase')'"
    }
} catch {
    Stop-Unchecked "$source - $($_.Exception.Message)"
}

$newest = $security[0]
foreach ($pack in $bundled.Keys) {
    Write-Output "$pack $($bundled[$pack])"
}
Write-Output "newest security release $($newest.Runtime), support phase $($metadata.'support-phase') ($source)"

# No more patches come after the end of support, so the comparison below would pass forever
if ($metadata.'support-phase' -eq 'eol') {
    Write-Output "::error::.NET $channel is out of support and gets no security patches; move to a supported version"
    exit 1
}
if ($lowest -lt $newest.Runtime) {
    Write-Output "::error::the exe bundles .NET runtime $lowest, security release $($newest.Runtime) is out; raise the SDK in global.json, then set a new tag"
    exit 1
}
Write-Output 'no newer security release'
exit 0
