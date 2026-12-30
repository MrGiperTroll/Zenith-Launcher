# PowerShell 7+; use on an offline, owner-controlled signing machine.
# This signs release metadata, not Windows executables. It never generates a private key.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Version,
    [Parameter(Mandatory)][string]$Installer,
    [Parameter(Mandatory)][string]$PrivateKeyPem,
    [Parameter(Mandatory)][string]$PinnedPublicKeyPem,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [ValidateRange(1,30)][int]$ValidDays = 14
)
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSEdition -ne 'Core') { throw 'PowerShell 7+ is required.' }
$parsed = [version]::new(0,0,0)
if (-not [version]::TryParse($Version,[ref]$parsed) -or $parsed.Build -lt 0 -or $parsed.Revision -ne -1 -or $parsed.ToString(3) -cne $Version) {
    throw 'Version must be a canonical major.minor.patch value.'
}
$installerInfo = Get-Item -LiteralPath $Installer
$name = "ZenithLauncher_Setup_v$Version.exe"
if ($installerInfo.PSIsContainer -or $installerInfo.Name -cne $name) {
    throw 'Installer filename must match the selected version.'
}
$output = Get-Item -LiteralPath $OutputDirectory
if (-not $output.PSIsContainer) { throw 'Supply an existing output directory.' }
$manifestPath = Join-Path $output.FullName 'UpdateManifest.json'
$signaturePath = Join-Path $output.FullName 'UpdateManifest.sig'
if ((Test-Path -LiteralPath $manifestPath) -or (Test-Path -LiteralPath $signaturePath)) {
    throw 'Manifest or signature already exists; sign into an empty output directory.'
}
$private = (Get-Item -LiteralPath $PrivateKeyPem).FullName
$public = (Get-Item -LiteralPath $PinnedPublicKeyPem).FullName

# PEM import and Span-based .NET cryptography stay inside a small typed bridge.
if (-not ('ZenithReleaseManifestSigner' -as [type])) {
    Add-Type -TypeDefinition @"
using System;
using System.IO;
using System.Security.Cryptography;
public static class ZenithReleaseManifestSigner
{
    public static byte[] Sign(string privatePath, string publicPath, byte[] manifest)
    {
        using ECDsa key = ECDsa.Create();
        using ECDsa pin = ECDsa.Create();
        key.ImportFromPem(File.ReadAllText(privatePath));
        string publicPem = File.ReadAllText(publicPath).Trim();
        if (!publicPem.StartsWith("-----BEGIN PUBLIC KEY-----", StringComparison.Ordinal) ||
            !publicPem.EndsWith("-----END PUBLIC KEY-----", StringComparison.Ordinal) ||
            publicPem.Contains("PRIVATE KEY", StringComparison.Ordinal))
            throw new CryptographicException("The pin must be a public-only SPKI PEM.");
        pin.ImportFromPem(publicPem);
        if (key.KeySize != 256 || pin.KeySize != 256 ||
            key.ExportParameters(false).Curve.Oid.Value != "1.2.840.10045.3.1.7" ||
            pin.ExportParameters(false).Curve.Oid.Value != "1.2.840.10045.3.1.7" ||
            !CryptographicOperations.FixedTimeEquals(key.ExportSubjectPublicKeyInfo(), pin.ExportSubjectPublicKeyInfo()))
            throw new CryptographicException("Signer must match the independently provisioned P-256 pin.");
        byte[] signature = key.SignData(manifest, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        if (!pin.VerifyData(manifest, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
            throw new CryptographicException("Signature verification failed.");
        return signature;
    }
}
"@
}

$lease = [IO.File]::Open($installerInfo.FullName,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read)
try {
    if ($lease.Length -le 0 -or $lease.Length -gt 512MB) { throw 'Installer size is outside supported bounds.' }
    $digest = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($lease)).ToLowerInvariant()
    $issued = [DateTimeOffset]::UtcNow
    $manifest = [ordered]@{
        schemaVersion = 1
        repository = 'MrGiperTroll/Zenith-Launcher'
        version = $Version
        asset = $name
        length = $lease.Length
        sha256 = $digest
        issuedAt = $issued.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'",[Globalization.CultureInfo]::InvariantCulture)
        expiresAt = $issued.AddDays($ValidDays).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'",[Globalization.CultureInfo]::InvariantCulture)
    }
    $bytes = [Text.UTF8Encoding]::new($false).GetBytes(($manifest | ConvertTo-Json -Compress))
    $signature = [ZenithReleaseManifestSigner]::Sign($private,$public,$bytes)
    $m = [IO.File]::Open($manifestPath,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
    try { $m.Write($bytes,0,$bytes.Length); $m.Flush($true) } finally { $m.Dispose() }
    $s = [IO.File]::Open($signaturePath,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
    try { $s.Write($signature,0,$signature.Length); $s.Flush($true) } finally { $s.Dispose() }
} finally { $lease.Dispose() }
Write-Host 'Release manifest and detached signature prepared. No Authenticode signature was added.'