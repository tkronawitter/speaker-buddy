# Publishes speaker-buddy.exe as one self-contained file for Windows x64, so the presenting laptop
# needs no .NET runtime. No trimming: PowerPoint is read through late-bound COM, which trimming breaks.
# Compression roughly halves the file at the cost of unpacking into memory at every start. Kept
# after a measurement (#52): without it the setup is smaller (35 instead of 46.5 MB) and a warm start
# faster, but the cold start on the presenting laptop after a reboot was slower: median 1120 ms
# uncompressed against 610 ms compressed (3 reboots, time until the tray program is ready), and the
# first start of a new uncompressed file took 7.6 s against 0.7 s while Defender scanned it.
# Usage: pwsh tools/publish-laptop.ps1 [-Output <folder>] [-Describe <version>]
# -Describe replaces git describe as the version (GitDescribeOverride); only the installer test
# uses it, to build a second exe with another version. Never for a release.
param(
    [string] $Output = (Join-Path $PSScriptRoot '..\laptop\publish'),
    [string] $Describe
)

$ErrorActionPreference = 'Stop'

# Resolved against the caller's location before the Push-Location below, so -Output dist keeps
# meaning <caller's folder>\dist
$Output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)
$project = Join-Path $PSScriptRoot '..\laptop\src\SpeakerBuddy.App\SpeakerBuddy.App.csproj'

# dotnet finds global.json from the working directory upward, not from the project path: run from
# the repo root so the pinned SDK applies wherever the script is called from
$extra = @()
if ($Describe) {
    $extra += "-p:GitDescribeOverride=$Describe"
}

# The publish restores implicitly. RestoreLockedMode (#50): the exe gets exactly the packages in
# packages.lock.json, a mismatch fails instead of resolving anew. AuditAsError (#47): a known
# vulnerability or unreachable audit data fails the release, the CI installer build and a local
# publish alike. Neither covers the .NET runtime packs, which follow the SDK in global.json
Push-Location (Join-Path $PSScriptRoot '..')
try {
    dotnet publish $project @extra `
        --configuration Release `
        --runtime win-x64 `
        --self-contained true `
        --output $Output `
        -p:RestoreLockedMode=true `
        -p:AuditAsError=true `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:PublishTrimmed=false `
        -p:EnableCompressionInSingleFile=true `
        -p:DebugType=None
    if ($LASTEXITCODE -ne 0) {
        exit $LASTEXITCODE
    }
}
finally {
    Pop-Location
}

$exe = Get-Item (Join-Path $Output 'speaker-buddy.exe')
'{0} ({1:N1} MB)' -f $exe.FullName, ($exe.Length / 1MB)
