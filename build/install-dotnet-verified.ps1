# Installs a pinned .NET SDK and MAUI workload set for the sample's release job (bam.maui#89).  That job later holds the
# signing key, so it checks the toolchain before running any of it:
#   - dotnet-install.ps1 runs only if it carries a valid embedded Authenticode signature from Microsoft Corporation,
#     chaining to Microsoft's root.  A tampered or unsigned script fails; a new version Microsoft signs still runs, so
#     the script's signer is pinned, not its content.
#   - The SDK archive it downloads must match a pinned SHA-512 (Microsoft publishes it in the release metadata) before
#     any dotnet command runs.
#   - The SDK and the workload set are exact versions, checked again after installing.
#   pwsh build/install-dotnet-verified.ps1 -SdkVersion <v> -SdkSha512 <hash> -WorkloadVersion <v> -InstallDir <dir> [-Script <path>]
# -Script checks and runs a script already on disk instead of downloading one (for testing).  The SHA-512 of a release's
# win-x64 zip is in https://builds.dotnet.microsoft.com/dotnet/release-metadata/<major>.0/releases.json.
param(
    [Parameter(Mandatory)] [string] $SdkVersion,
    [Parameter(Mandatory)] [string] $SdkSha512,
    [Parameter(Mandatory)] [string] $WorkloadVersion,
    [Parameter(Mandatory)] [string] $InstallDir,
    [string] $Script
)
$ErrorActionPreference = 'Stop'

# Microsoft Root Certificate Authority 2011, which Microsoft's code-signing CAs chain to.
$MicrosoftRoot = '8F43288AD272F3103B6FB1428485EA3014C0BCFE'

$downloaded = -not $Script
$zip = Join-Path ([System.IO.Path]::GetTempPath()) ("dotnet-sdk-" + [guid]::NewGuid().ToString('N') + '.zip')
try {
    if ($downloaded) {
        $Script = Join-Path ([System.IO.Path]::GetTempPath()) ("dotnet-install-" + [guid]::NewGuid().ToString('N') + '.ps1')
        Invoke-WebRequest -Uri https://dot.net/v1/dotnet-install.ps1 -OutFile $Script
    }

    $signature = Get-AuthenticodeSignature -FilePath $Script
    $signer = $signature.SignerCertificate
    Write-Host "dotnet-install.ps1: $($signature.Status) ($($signature.SignatureType)), signed by '$($signer.Subject)', issued by '$($signer.Issuer)'"
    if ($signature.Status -ne 'Valid') { throw "dotnet-install.ps1's signature is $($signature.Status), not Valid. It isn't run." }
    # Embedded only: a catalog match is a different promise.
    if ($signature.SignatureType -ne 'Authenticode') { throw "dotnet-install.ps1's signature is $($signature.SignatureType), not an embedded Authenticode signature. It isn't run." }
    if ($signer.Subject -ne 'CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US') { throw "dotnet-install.ps1 is signed by '$($signer.Subject)', not Microsoft Corporation. It isn't run." }
    # Microsoft rotates its code-signing CAs, so the issuer is matched by name; the root is pinned by thumbprint.
    if ($signer.Issuer -notlike 'CN=Microsoft Code Signing PCA*, O=Microsoft Corporation, C=US') { throw "dotnet-install.ps1's certificate was issued by '$($signer.Issuer)', not a Microsoft code-signing CA. It isn't run." }
    $chain = New-Object System.Security.Cryptography.X509Certificates.X509Chain
    $chain.ChainPolicy.RevocationMode = [System.Security.Cryptography.X509Certificates.X509RevocationMode]::NoCheck
    [void] $chain.Build($signer)
    $root = $chain.ChainElements[$chain.ChainElements.Count - 1].Certificate
    if ($root.Thumbprint -ne $MicrosoftRoot) { throw "dotnet-install.ps1's certificate chains to '$($root.Subject)' ($($root.Thumbprint)), not Microsoft Root Certificate Authority 2011. It isn't run. If Microsoft moved to a new root, check it and update the thumbprint here." }

    # Running a script doesn't set $LASTEXITCODE unless it calls exit, so start from 0.
    $global:LASTEXITCODE = 0
    & $Script -Version $SdkVersion -InstallDir $InstallDir -KeepZip -ZipPath $zip
    if ($LASTEXITCODE -ne 0) { throw "dotnet-install.ps1 failed with $LASTEXITCODE." }
    if (-not (Test-Path $zip)) { throw "dotnet-install.ps1 kept no archive at $zip, so the SDK can't be checked. Nothing from it is run." }
    $hash = (Get-FileHash -Path $zip -Algorithm SHA512).Hash
    Write-Host "SDK archive SHA-512 $hash"
    if ($hash -ne $SdkSha512) {
        Remove-Item -Recurse -Force -Path $InstallDir
        throw "The SDK archive's SHA-512 is $hash, not the pinned $SdkSha512. The extracted SDK was removed and nothing from it was run."
    }

    $dotnet = Join-Path $InstallDir 'dotnet.exe'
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
    Remove-Item -Force -ErrorAction SilentlyContinue -Path $zip
    if ($downloaded -and $Script) { Remove-Item -Force -ErrorAction SilentlyContinue -Path $Script }
}
