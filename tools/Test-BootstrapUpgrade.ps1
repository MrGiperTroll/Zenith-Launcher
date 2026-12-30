# Only the reviewed, disposable runner may install either package.
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or
    $env:GITHUB_REPOSITORY -ne 'MrGiperTroll/Zenith-Launcher' -or $env:GITHUB_REF -ne 'refs/heads/main') {
    throw 'Requires a disposable GitHub-hosted main build.'
}
$bootstrap = 'bootstrap/ZenithLauncher_Setup_v1.8.6.exe'
if ((Get-FileHash $bootstrap).Hash -ne '84d222495286b1e80844ce8e045cf93ffbee1be5c115998dd2e95834109657ad') {
    throw 'Published 1.8.6 installer digest mismatch.'
}
$version = @(([xml](Get-Content ZenithLauncher.csproj -Raw)).Project.PropertyGroup.Version | Where-Object { $_ })[0]
if ($version -cne '1.8.7') { throw 'This test targets the first upgrade from the bootstrap.' }
$setup = Get-Item "candidate/ZenithLauncher_Setup_v$version.exe"
$portable = Get-Item "candidate/ZenithLauncher_Portable_v$version.zip"
$digest = (Get-FileHash $setup.FullName).Hash.ToLowerInvariant()
$zipDigest = (Get-FileHash $portable.FullName).Hash.ToLowerInvariant()
if ((Get-Content -Raw candidate/SHA256SUMS.txt) -cne "$digest  $($setup.Name)`n$zipDigest  $($portable.Name)`n") {
    throw 'Candidate checksums differ.'
}
# The helper and manifest verifier must be byte-for-byte the bootstrap implementation.
git diff --exit-code 708a79f7c2b4a0e4cc470e4471e259cfdffb924b HEAD -- Services/IUpdateService.cs Services/SignedUpdateManifest.cs
if ($LASTEXITCODE) { throw 'Unexpected change to bootstrap verifier or helper.' }
$cs = "#nullable enable`n" + (Get-Content -Raw Services/SignedUpdateManifest.cs)
$cs += @"

public static class BootstrapVerifier
{
    public static bool Accept(byte[] json, byte[] sig, string name, long size, string hash) =>
        SignedUpdateManifest.Verify(json, sig, SignedUpdateManifest.ProductionPublicKey,
            "1.8.6", "1.8.7", name, size, hash, DateTimeOffset.UtcNow);
}
"@
Add-Type -TypeDefinition $cs
$json = [IO.File]::ReadAllBytes((Resolve-Path candidate/UpdateManifest.json).Path)
$sig = [IO.File]::ReadAllBytes((Resolve-Path candidate/UpdateManifest.sig).Path)
if (![ZenithLauncher.Services.BootstrapVerifier]::Accept($json,$sig,$setup.Name,$setup.Length,$digest)) {
    throw 'Bootstrap rejected the candidate manifest.'
}
Expand-Archive -LiteralPath $portable.FullName -DestinationPath portable
$app = 'portable/Zenith Launcher.exe'
foreach ($file in $bootstrap,$setup.FullName,$app) {
    $trust = Get-AuthenticodeSignature -LiteralPath $file
    if ($trust.Status -ne 'NotSigned' -or $trust.SignatureType -ne 'None' -or
        $trust.SignerCertificate -or $trust.TimeStamperCertificate) { throw "Unexpected signature status on $file" }
}
Write-Host "Verified signed metadata for $digest and portable checksum $zipDigest"
& "$PSScriptRoot/Test-HostedUpdateCandidate.ps1" -SetupPath $setup.FullName -PublishedLauncher $app -BootstrapPath $bootstrap
