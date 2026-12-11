<#
.SYNOPSIS
Builds the per-user setup speaker-buddy-setup-<version>.exe from a published speaker-buddy.exe (#52).

.DESCRIPTION
Reads the product version (git describe) and the numeric file version from the exe and compiles
installer/speaker-buddy.iss with Inno Setup. It does not publish: run tools/publish-laptop.ps1
first (and sign the exe before this, once #3 signs it).

Inno Setup comes from a pinned release asset: the download must match the SHA-256 below and carry
a valid signature of the pinned signer, or the build fails; there is no fallback to another
version. On a machine that has Inno Setup already, pass its ISCC.exe with -Iscc: only its version
(from its uninstall entry) is checked, so use it for local builds, never for a release. Move the pin by hand: version, URL,
hash and signer together.

.EXAMPLE
pwsh tools/publish-laptop.ps1
pwsh tools/build-installer.ps1

.EXAMPLE
pwsh tools/build-installer.ps1 -Exe dist/speaker-buddy.exe -Output dist
#>
param(
    [string] $Exe = (Join-Path $PSScriptRoot '..\laptop\publish\speaker-buddy.exe'),
    [string] $Output,
    [string] $Iscc,
    # Signing hook for #3, unused until then: the sign command ISCC runs, with $f for the file,
    # e.g. 'signtool sign /fd sha256 ... $f'. It signs the setup and the uninstaller inside it
    [string] $SignTool
)

$ErrorActionPreference = 'Stop'

# Pinned Inno Setup (checked 2026-12-11: the hash matches the digest GitHub shows for the asset)
$InnoVersion = '7.1.1'
$InnoUrl = 'https://github.com/jrsoftware/issrc/releases/download/is-7_1_1/innosetup-7.1.1-x64.exe'
$InnoSha256 = '8A5A6711C3766A6E5FB74F280BA0E3551E719CE94538D901FDBD1F8F9920B3F0'
$InnoSignerSubject = 'CN=Pyrsys B.V., O=Pyrsys B.V., S=Noord-Holland, C=NL'
$InnoSignerThumbprint = 'E0AB19C8D38CBF9C44709925122A7A02F8C70CB7'

$Exe = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Exe)
if (-not (Test-Path -LiteralPath $Exe -PathType Leaf)) {
    throw "published exe not found: $Exe (run tools/publish-laptop.ps1 first)"
}
if (-not $Output) {
    $Output = Split-Path -Parent $Exe
}
$Output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)
$script = Join-Path $PSScriptRoot '..\installer\speaker-buddy.iss'

# ISCC.exe carries no version in its file properties (0.0.0.0), so the version comes from the
# uninstall entry Inno Setup's own setup wrote for the folder ISCC.exe lies in
function Assert-InnoVersion([string] $Path) {
    $folder = (Split-Path -Parent (Resolve-Path -LiteralPath $Path).ProviderPath).TrimEnd('\') + '\'
    $entries = @('HKCU:\Software', 'HKLM:\Software', 'HKLM:\Software\WOW6432Node') | ForEach-Object {
        Get-ChildItem -Path "$_\Microsoft\Windows\CurrentVersion\Uninstall" -ErrorAction SilentlyContinue
    } | ForEach-Object { Get-ItemProperty -LiteralPath $_.PSPath } | Where-Object {
        $_.InstallLocation -and ($_.InstallLocation.TrimEnd('\') + '\') -eq $folder
    }
    $versions = @($entries | ForEach-Object { $_.DisplayVersion })
    if ($versions -notcontains $InnoVersion) {
        # What is registered, to see a changed key layout in the log
        @('HKCU:\Software', 'HKLM:\Software', 'HKLM:\Software\WOW6432Node') | ForEach-Object {
            Get-ChildItem -Path "$_\Microsoft\Windows\CurrentVersion\Uninstall" -ErrorAction SilentlyContinue
        } | ForEach-Object { Get-ItemProperty -LiteralPath $_.PSPath } | Where-Object { $_.DisplayName -like 'Inno Setup*' } |
            ForEach-Object { Write-Host "registered: $($_.DisplayName) $($_.DisplayVersion) at $($_.InstallLocation)" }
        throw "Inno Setup at $Path is version '$($versions -join ', ')', pinned is $InnoVersion"
    }
}

# Downloads, checks and installs the pinned Inno Setup into a folder of its own; reused by a second
# call in the same job
function Get-Iscc {
    $temp = if ($env:RUNNER_TEMP) { $env:RUNNER_TEMP } else { [System.IO.Path]::GetTempPath() }
    $dir = Join-Path $temp "inno-setup-$InnoVersion"
    $iscc = Join-Path $dir 'ISCC.exe'
    if (Test-Path -LiteralPath $iscc) {
        Assert-InnoVersion $iscc
        return $iscc
    }

    $setup = Join-Path $temp "innosetup-$InnoVersion-x64.exe"
    Invoke-WebRequest -Uri $InnoUrl -OutFile $setup -MaximumRetryCount 3 -RetryIntervalSec 5 -TimeoutSec 300

    # The hash check comes before anything of the download runs
    $hash = (Get-FileHash -LiteralPath $setup -Algorithm SHA256).Hash
    if ($hash -ne $InnoSha256) {
        Remove-Item -LiteralPath $setup -Force
        throw "Inno Setup download has SHA-256 $hash, pinned is $InnoSha256"
    }
    $signature = Get-AuthenticodeSignature -LiteralPath $setup
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Thumbprint -ne $InnoSignerThumbprint `
            -or $signature.SignerCertificate.Subject -ne $InnoSignerSubject) {
        throw "Inno Setup download: signature $($signature.Status), signer $($signature.SignerCertificate.Subject) $($signature.SignerCertificate.Thumbprint)"
    }

    $process = Start-Process -FilePath $setup -Wait -PassThru -ArgumentList @(
        '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/SP-', '/CURRENTUSER', '/NOICONS', "/DIR=`"$dir`"")
    if ($process.ExitCode -ne 0 -or -not (Test-Path -LiteralPath $iscc)) {
        throw "Inno Setup install failed with exit code $($process.ExitCode)"
    }
    Assert-InnoVersion $iscc
    return $iscc
}

if ($Iscc) {
    Assert-InnoVersion $Iscc
} else {
    $Iscc = Get-Iscc
}

$info = (Get-Item -LiteralPath $Exe).VersionInfo
$tag = $info.ProductVersion
$numeric = $info.FileVersion
if (-not $tag -or -not $numeric) {
    throw "the exe has no product or file version: '$tag' / '$numeric'"
}

$arguments = @('/Q', "/DExePath=$Exe", "/DAppTag=$tag", "/DAppNumericVersion=$numeric", "/O$Output")
if ($SignTool) {
    $arguments += @('/DSignToolName=speakerbuddy', "/Sspeakerbuddy=$SignTool")
}
& $Iscc @arguments $script
if ($LASTEXITCODE -ne 0) {
    throw "ISCC failed with exit code $LASTEXITCODE"
}

$setupFile = Get-Item -LiteralPath (Join-Path $Output "speaker-buddy-setup-$tag.exe")
$setupInfo = $setupFile.VersionInfo
# Inno Setup pads the version strings of the setup with spaces
$setupProduct = "$($setupInfo.ProductVersion)".Trim()
$setupNumeric = "$($setupInfo.FileVersion)".Trim()
if ($setupProduct -ne $tag -or $setupNumeric -ne $numeric) {
    throw "setup versions '$setupProduct' / '$setupNumeric' differ from the exe's '$tag' / '$numeric'"
}

$exeFile = Get-Item -LiteralPath $Exe
'{0} ({1:N1} MB), from {2} ({3:N1} MB), version {4} / {5}' -f $setupFile.FullName, ($setupFile.Length / 1MB),
    $exeFile.Name, ($exeFile.Length / 1MB), $tag, $numeric
exit 0
