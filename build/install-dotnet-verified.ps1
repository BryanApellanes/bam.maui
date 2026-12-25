# Installs a pinned .NET SDK and MAUI workload set for the sample's release job (bam.maui#89).  That job later holds the
# signing key, so it runs only toolchain bits it has checked: dotnet-install.ps1 must carry Microsoft's valid Authenticode
# signature, and the SDK and workload set are exact versions, checked again after installing.  A changed upstream script
# or a new release fails here instead of running.
#   pwsh build/install-dotnet-verified.ps1 -SdkVersion 10.0.405 -WorkloadVersion 10.0.405.2 -InstallDir <dir> [-Script <path>]
# -Script checks and runs a script already on disk instead of downloading one (for testing).
param(
    [Parameter(Mandatory)] [string] $SdkVersion,
    [Parameter(Mandatory)] [string] $WorkloadVersion,
    [Parameter(Mandatory)] [string] $InstallDir,
    [string] $Script
)
$ErrorActionPreference = 'Stop'

if (-not $Script) {
    $Script = Join-Path ([System.IO.Path]::GetTempPath()) ("dotnet-install-" + [guid]::NewGuid().ToString('N') + '.ps1')
    Invoke-WebRequest -Uri https://dot.net/v1/dotnet-install.ps1 -OutFile $Script
}

$signature = Get-AuthenticodeSignature -FilePath $Script
$signer = $signature.SignerCertificate
Write-Host "dotnet-install.ps1: $($signature.Status), signed by '$($signer.Subject)', issued by '$($signer.Issuer)'"
if ($signature.Status -ne 'Valid') { throw "dotnet-install.ps1's signature is $($signature.Status), not Valid. It isn't run." }
if ($signer.Subject -ne 'CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US') { throw "dotnet-install.ps1 is signed by '$($signer.Subject)', not Microsoft Corporation. It isn't run." }
# Microsoft rotates its code-signing certificates, so the issuing CA is matched by name rather than a thumbprint.
if ($signer.Issuer -notlike 'CN=Microsoft Code Signing PCA*, O=Microsoft Corporation, C=US') { throw "dotnet-install.ps1's certificate was issued by '$($signer.Issuer)', not a Microsoft code-signing CA. It isn't run." }

# Running a script doesn't set $LASTEXITCODE unless it calls exit, so start from 0.
$global:LASTEXITCODE = 0
& $Script -Version $SdkVersion -InstallDir $InstallDir
if ($LASTEXITCODE -ne 0) { throw "dotnet-install.ps1 failed with $LASTEXITCODE." }
$dotnet = Join-Path $InstallDir 'dotnet.exe'
& $dotnet workload install maui --version $WorkloadVersion
if ($LASTEXITCODE -ne 0) { throw "dotnet workload install failed with $LASTEXITCODE." }

# A pin that silently fell back to something else fails too.
$sdk = (& $dotnet --version | Out-String).Trim()
$workloads = (& $dotnet workload --version | Out-String).Trim()
Write-Host "SDK $sdk, workload set $workloads"
if ($sdk -ne $SdkVersion) { throw "Installed SDK $sdk, not the pinned $SdkVersion." }
if ($workloads -ne $WorkloadVersion) { throw "Installed workload set $workloads, not the pinned $WorkloadVersion." }
