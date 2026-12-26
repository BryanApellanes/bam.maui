# Installs a pinned .NET SDK and MAUI workload set for the release builds (bam.maui#89, #111): the sample's release job,
# the nuget pack and the build job's release check.  The release job later holds the signing key, so nothing from the
# toolchain runs until it is checked:
#   - The SDK zip is downloaded from Microsoft's release URL and must match a pinned SHA-512 before any of it is read.
#     The hash pins the exact bytes, so Microsoft's install script isn't used: it unpacks before anything could check
#     the archive, and it doesn't keep entries inside its target folder.
#   - The zip is unpacked with ZipFile.ExtractToDirectory, which refuses an entry that would land outside InstallDir.
#   - The SDK and the workload set are exact versions, checked again after installing.
#   pwsh build/install-dotnet-verified.ps1 -SdkVersion <v> -SdkSha512 <hash> -WorkloadVersion <v> -InstallDir <dir> [-SdkZip <path>]
# The SHA-512 of a release's win-x64 zip is in https://builds.dotnet.microsoft.com/dotnet/release-metadata/<major>.0/releases.json.
# -SdkZip checks and unpacks a zip already on disk instead of downloading one (for testing).
param(
    [Parameter(Mandatory)] [string] $SdkVersion,
    [Parameter(Mandatory)] [string] $SdkSha512,
    [Parameter(Mandatory)] [string] $WorkloadVersion,
    [Parameter(Mandatory)] [string] $InstallDir,
    [string] $SdkZip
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem

$downloaded = -not $SdkZip
try {
    if ($downloaded) {
        $SdkZip = Join-Path ([System.IO.Path]::GetTempPath()) ("dotnet-sdk-" + [guid]::NewGuid().ToString('N') + '.zip')
        $url = "https://builds.dotnet.microsoft.com/dotnet/Sdk/$SdkVersion/dotnet-sdk-$SdkVersion-win-x64.zip"
        Write-Host "Downloading $url"
        Invoke-WebRequest -Uri $url -OutFile $SdkZip
    }

    # Nothing in the zip is read before this comparison.
    $hash = (Get-FileHash -Path $SdkZip -Algorithm SHA512).Hash
    Write-Host "SDK archive SHA-512 $hash"
    if ($hash -ne $SdkSha512) { throw "The SDK archive's SHA-512 is $hash, not the pinned $SdkSha512. Nothing was unpacked." }

    if (Test-Path $InstallDir) { throw "$InstallDir already exists; the SDK is unpacked only into a new folder." }
    # Throws on an entry whose path resolves outside InstallDir; whatever it unpacked first is removed.
    try { [System.IO.Compression.ZipFile]::ExtractToDirectory($SdkZip, $InstallDir) }
    catch { Remove-Item -Recurse -Force -ErrorAction SilentlyContinue -Path $InstallDir; throw }

    $dotnet = Join-Path $InstallDir 'dotnet.exe'
    $global:LASTEXITCODE = 0
    & $dotnet workload install maui --version $WorkloadVersion
    if ($LASTEXITCODE -ne 0) { throw "dotnet workload install failed with $LASTEXITCODE." }

    # A pin that silently fell back to something else fails too.
    $sdk = (& $dotnet --version | Out-String).Trim()
    $workloads = (& $dotnet workload --version | Out-String).Trim()
    Write-Host "SDK $sdk, workload set $workloads"
    if ($sdk -ne $SdkVersion) { throw "Installed SDK $sdk, not the pinned $SdkVersion." }
    if ($workloads -ne $WorkloadVersion) { throw "Installed workload set $workloads, not the pinned $WorkloadVersion." }
}
finally {
    if ($downloaded -and $SdkZip) { Remove-Item -Force -ErrorAction SilentlyContinue -Path $SdkZip }
}
