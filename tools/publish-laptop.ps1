# Publishes speaker-buddy.exe as one self-contained file for Windows x64, so the presenting laptop
# needs no .NET runtime. No trimming: PowerPoint is read through late-bound COM, which trimming breaks.
# Compression roughly halves the file at the cost of unpacking into memory at every start.
# Usage: pwsh tools/publish-laptop.ps1 [-Output <folder>] [-Describe <version>] [-NoCompress]
# -Describe replaces git describe as the version (GitDescribeOverride); only the installer test
# uses it, to build a second exe with another version. Never for a release.
# -NoCompress publishes without single-file compression (#52 step 4 measures both)
param(
    [string] $Output = (Join-Path $PSScriptRoot '..\laptop\publish'),
    [string] $Describe,
    [switch] $NoCompress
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

Push-Location (Join-Path $PSScriptRoot '..')
try {
    dotnet publish $project @extra `
        --configuration Release `
        --runtime win-x64 `
        --self-contained true `
        --output $Output `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:PublishTrimmed=false `
        "-p:EnableCompressionInSingleFile=$(-not $NoCompress)" `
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
