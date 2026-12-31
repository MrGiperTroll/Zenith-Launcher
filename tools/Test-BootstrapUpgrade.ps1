# Only the reviewed, disposable runner may install either package.
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or
    $env:GITHUB_REPOSITORY -ne 'MrGiperTroll/Zenith-Launcher' -or $env:GITHUB_REF -ne 'refs/heads/main') {
    throw 'Requires a disposable GitHub-hosted main build.'
}
# Advance this independently checked baseline and expected target for each
# stable-release review. Do not take these trust anchors from candidate metadata.
$bootstrapVersion = '1.8.7'
$expectedVersion = '1.8.8'
$bootstrapCommit = '9ce32d925a57e44f0d78f3499bd3ed13a596db4e'
$bootstrapSha256 = '8941e673e3775dff49fa96acdfddb5df30be90d377942545983632c28227edb8'
$bootstrap = "bootstrap/ZenithLauncher_Setup_v$bootstrapVersion.exe"
if ((Get-FileHash -LiteralPath $bootstrap -Algorithm SHA256).Hash -ne $bootstrapSha256) {
    throw "Published $bootstrapVersion installer digest mismatch."
}
$version = @(([xml](Get-Content ZenithLauncher.csproj -Raw)).Project.PropertyGroup.Version | Where-Object { $_ })[0]
if ($version -cne $expectedVersion) { throw "This test targets the reviewed $bootstrapVersion to $expectedVersion upgrade." }
$setup = Get-Item "candidate/ZenithLauncher_Setup_v$version.exe"
$portable = Get-Item "candidate/ZenithLauncher_Portable_v$version.zip"
$digest = (Get-FileHash $setup.FullName).Hash.ToLowerInvariant()
$zipDigest = (Get-FileHash $portable.FullName).Hash.ToLowerInvariant()
if ((Get-Content -Raw candidate/SHA256SUMS.txt) -cne "$digest  $($setup.Name)`n$zipDigest  $($portable.Name)`n") {
    throw 'Candidate checksums differ.'
}
# The helper and manifest verifier must be byte-for-byte the bootstrap implementation.
git diff --exit-code $bootstrapCommit HEAD -- Services/IUpdateService.cs Services/SignedUpdateManifest.cs
if ($LASTEXITCODE) { throw 'Unexpected change to bootstrap verifier or helper.' }
$cs = "#nullable enable`n" + (Get-Content -Raw Services/SignedUpdateManifest.cs)
$cs += @"

public static class BootstrapVerifier
{
    public static bool Accept(byte[] json, byte[] sig, string name, long size, string hash) =>
        SignedUpdateManifest.Verify(json, sig, SignedUpdateManifest.ProductionPublicKey,
            "$bootstrapVersion", "$expectedVersion", name, size, hash, DateTimeOffset.UtcNow);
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
& "$PSScriptRoot/Test-HostedUpdateCandidate.ps1" -SetupPath $setup.FullName -PublishedLauncher $app -BootstrapPath $bootstrap -BootstrapVersion $bootstrapVersion -BootstrapSha256 $bootstrapSha256
