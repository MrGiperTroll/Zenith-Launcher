# =============================================================================
#  Zenith Launcher - Release installer build script
#  Steps:
#    1. Validate version and run the external Release test suite
#    2. Publish clean self-contained single-file win-x64 Release
#    3. Compile the Inno Setup installer -> staging\ZenithLauncher_Setup_v<Version>.exe
#
#  Usage:
#     powershell -ExecutionPolicy Bypass -File installer\Build-Installer.ps1 [-Version 1.3.0] [-SkipTests]
# =============================================================================
param([string]$Version = "", [switch]$SkipTests,
    [ValidateSet('Local','Prepare','Package','Finalize')][string]$Stage = 'Local')
$ErrorActionPreference = 'Stop'

$root       = Split-Path -Parent $PSScriptRoot
$csproj     = Join-Path $root 'ZenithLauncher.csproj'
$iss        = Join-Path $PSScriptRoot 'setup.iss'
$publishDir = Join-Path $root 'publish\win-x64-singlefile'
$outputDir = Join-Path $root 'bin\unsigned-local'
if ($Stage -ne 'Local') {
    if ($env:GITHUB_ACTIONS -ne 'true' -or $SkipTests) { throw 'Use the protected signed Windows workflow.' }
    $outputDir = Join-Path $root 'bin\signing'
}
function Assert-ZenithSignature([string]$Path) {
    $sig = Get-AuthenticodeSignature -LiteralPath $Path
    if ($sig.SignatureType -ne 'Authenticode' -or $sig.Status -ne 'Valid' -or !$sig.TimeStamperCertificate -or !$env:ZENITH_SIGNER -or
        $sig.SignerCertificate.Subject -ne $env:ZENITH_SIGNER) { throw "Invalid signer, signature or timestamp on $Path" }
    $v = (Get-Item -LiteralPath $Path).VersionInfo
    if ($v.ProductVersion -ne $Version) { throw "Unexpected product version on $Path" }
    if ($v.ProductName -ne 'Zenith Launcher') { throw "Unexpected product on $Path" }
    if ("$($v.FileMajorPart).$($v.FileMinorPart).$($v.FileBuildPart).$($v.FilePrivatePart)" -ne $binaryVersion) { throw "Unexpected version on $Path" }
}

if (-not $Version) {
    [xml]$projXml = Get-Content -LiteralPath $csproj
    $Version = ($projXml.Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1)
}
if (-not $Version) { throw "Version not found in ZenithLauncher.csproj and -Version was not specified." }
$Version = $Version.Trim() -replace '^[vV]', ''
if ($Version -notmatch '^(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})$') {
    throw 'Expected a numeric major.minor.patch version.'
}
foreach ($part in $Version.Split('.')) {
    if ([int]$part -gt 65534) { throw 'Version component exceeds the assembly limit (65534).' }
}
$binaryVersion = "${Version}.0"

if ($Stage -in 'Prepare','Local') {
if ($SkipTests) {
    Write-Warning 'Release tests explicitly skipped (-SkipTests).'
} else {
    $tests = Join-Path $root 'tests\ZenithLauncher.Tests\ZenithLauncher.Tests.csproj'
    if (-not (Test-Path -LiteralPath $tests -PathType Leaf)) { throw "Missing test project: $tests" }
    Write-Host 'Running Release tests...' -ForegroundColor Cyan
    Push-Location (Split-Path -Parent $tests)
    try {
        dotnet.exe test $tests -c Release -m:1 --disable-build-servers -nr:false
        if ($LASTEXITCODE -ne 0) { throw "Release tests failed (exit $LASTEXITCODE)" }
    } finally { Pop-Location }
}

}
# --- 0. Locate ISCC.exe ------------------------------------------------------
$iscc = @(
    "C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
    "C:\Program Files\Inno Setup 6\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1

if (-not $iscc) {
    $cmd = Get-Command ISCC.exe -ErrorAction SilentlyContinue
    if ($cmd) { $iscc = $cmd.Source }
}
if (-not $iscc) { throw "ISCC.exe not found. Install Inno Setup 6 first." }
Write-Host "ISCC    : $iscc" -ForegroundColor Cyan
Write-Host "Version : $Version" -ForegroundColor Cyan

if ($Stage -in 'Prepare','Local') {
# --- 1. Publish single-file self-contained -----------------------------------
Write-Host "`n[1/2] Publishing single-file self-contained win-x64 Release (v$Version)..." -ForegroundColor Cyan
if (Test-Path -LiteralPath $publishDir) {
    Remove-Item -LiteralPath $publishDir -Recurse -Force
}
Push-Location $root
try {
    dotnet.exe publish $csproj -c Release -p:IncludeSourceRevisionInInformationalVersion=false -m:1 --disable-build-servers -nr:false -p:PublishProfile=win-x64-singlefile
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed (exit $LASTEXITCODE)" }
} finally { Pop-Location }

& (Join-Path $PSScriptRoot 'Write-Notices.ps1') -Destination $publishDir
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Privacy.txt') -Destination $publishDir
$appExe = Join-Path $publishDir 'Zenith Launcher.exe'
$info = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($appExe)
$actual = '{0}.{1}.{2}.{3}' -f $info.FileMajorPart, $info.FileMinorPart, $info.FileBuildPart, $info.FilePrivatePart
if ($info.ProductVersion -ne $Version) { throw "Published product version mismatch: $($info.ProductVersion)" }
if ($actual -ne $binaryVersion) { throw "Published file version mismatch: $actual (expected $binaryVersion)" }

# Ensure PLUGINS_AI_GUIDE.md and ZenithLauncher.PluginApi.dll ship alongside the app binary
$guideSrc = Join-Path $root 'PLUGINS_AI_GUIDE.md'
if (-not (Test-Path -LiteralPath $guideSrc)) { throw "Missing PLUGINS_AI_GUIDE.md at $guideSrc" }
Copy-Item -LiteralPath $guideSrc -Destination (Join-Path $publishDir 'PLUGINS_AI_GUIDE.md') -Force

$pluginApiDll = Join-Path $root 'PluginApi\bin\Release\net10.0\ZenithLauncher.PluginApi.dll'
if (-not (Test-Path -LiteralPath $pluginApiDll -PathType Leaf)) { throw "Missing Plugin API: $pluginApiDll" }
$stagedApi = Join-Path $publishDir 'ZenithLauncher.PluginApi.dll'
Copy-Item -LiteralPath $pluginApiDll -Destination $stagedApi -Force
if (-not (Test-Path -LiteralPath $stagedApi -PathType Leaf) -or (Get-Item -LiteralPath $stagedApi).Length -eq 0) {
    throw "Missing or empty staged Plugin API: $stagedApi"
}

# Ensure built-in bundled plugins ship in BundledPlugins\
$bundledSrc = Join-Path $root 'BundledPlugins'
$bundledDest = Join-Path $publishDir 'BundledPlugins'
if (-not (Test-Path -LiteralPath $bundledSrc)) { throw "Missing BundledPlugins directory at $bundledSrc" }
if (Test-Path -LiteralPath $bundledDest) { Remove-Item -LiteralPath $bundledDest -Recurse -Force }
New-Item -ItemType Directory -Force -Path $bundledDest | Out-Null
Copy-Item -Path (Join-Path $bundledSrc '*') -Destination $bundledDest -Recurse -Force

$particlesDll = Join-Path $root 'BundledPluginSrc\BackgroundParticlesPlugin\bin\Release\net10.0-windows\BackgroundParticlesPlugin.dll'
if (-not (Test-Path -LiteralPath $particlesDll -PathType Leaf)) { throw "Missing bundled BackgroundParticlesPlugin: $particlesDll" }
$particlesDest = Join-Path $bundledDest 'background-particles'
New-Item -ItemType Directory -Force -Path $particlesDest | Out-Null
Copy-Item -LiteralPath $particlesDll -Destination (Join-Path $particlesDest 'BackgroundParticlesPlugin.dll') -Force

foreach ($requiredBundled in @('crash-doctor.js', 'background-particles\BackgroundParticlesPlugin.dll')) {
    $checkPath = Join-Path $bundledDest $requiredBundled
    if (-not (Test-Path -LiteralPath $checkPath -PathType Leaf)) {
        throw "Missing staged bundled plugin asset: $checkPath"
    }
}

}
$appExe = Join-Path $publishDir 'Zenith Launcher.exe'
if ($Stage -eq 'Prepare') { return }
if ($Stage -eq 'Package') {
    $signed = Join-Path $root 'bin\signed-app\Zenith Launcher.exe'
    Assert-ZenithSignature $signed
    Copy-Item -LiteralPath $signed -Destination $appExe -Force
}
if ($Stage -ne 'Finalize') {
# --- 2. Package portable ZIP & compile installer ------------------------------
Write-Host "`n[2/3] Packaging portable archive -> staging\ZenithLauncher_Portable_v$Version.zip" -ForegroundColor Cyan
if (-not (Test-Path -LiteralPath $outputDir)) {
    New-Item -ItemType Directory -Force -Path $outputDir | Out-Null
}
$portableZip = Join-Path $outputDir "ZenithLauncher_Portable_v$Version.zip"
if (Test-Path -LiteralPath $portableZip) {
    Remove-Item -LiteralPath $portableZip -Force
}
$portableStage = Join-Path $outputDir ".portable-stage-$Version"
if (Test-Path -LiteralPath $portableStage) {
    Remove-Item -LiteralPath $portableStage -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $portableStage | Out-Null
try {
    Copy-Item -Path (Join-Path $publishDir '*') -Destination $portableStage -Recurse -Force
    Get-ChildItem -LiteralPath $portableStage -Filter '*.pdb' -Recurse -File | Remove-Item -Force
    Compress-Archive -Path (Join-Path $portableStage '*') -DestinationPath $portableZip -CompressionLevel Optimal
} finally {
    if (Test-Path -LiteralPath $portableStage) {
        Remove-Item -LiteralPath $portableStage -Recurse -Force
    }
}
if (-not (Test-Path -LiteralPath $portableZip -PathType Leaf)) {
    throw "Expected portable archive not found: $portableZip"
}

Write-Host "`n[3/3] Compiling installer -> staging\ZenithLauncher_Setup_v$Version.exe`n" -ForegroundColor Cyan
# ISCC uses its own working directory; run from the installer folder so relative
# Source paths in setup.iss resolve against the installer\ directory.
Push-Location $PSScriptRoot
try {
    & $iscc "/O$outputDir" "/DMyAppVersion=$Version" $iss
    if ($LASTEXITCODE -ne 0) { throw "ISCC compilation failed (exit $LASTEXITCODE)" }
} finally { Pop-Location }

    if ($Stage -eq 'Package') { return }
    Write-Warning 'Unsigned local test build only. Do not distribute.'
    return
}
$portableZip = Join-Path $outputDir "ZenithLauncher_Portable_v$Version.zip"
$exe = Join-Path $root "bin\signed-installer\ZenithLauncher_Setup_v$Version.exe"
Assert-ZenithSignature $exe
Assert-ZenithSignature $appExe
$verify = Join-Path $outputDir 'verify'
Expand-Archive -LiteralPath $portableZip -DestinationPath $verify -Force
$portableApp = Join-Path $verify 'Zenith Launcher.exe'
Assert-ZenithSignature $portableApp
if ((Get-FileHash $portableApp).Hash -ne (Get-FileHash $appExe).Hash) { throw 'Launcher mismatch' }
$outputDir = Join-Path $root 'Output'
New-Item -ItemType Directory -Path $outputDir -Force | Out-Null
Copy-Item -LiteralPath $exe,$portableZip -Destination $outputDir -Force
if (Test-Path -LiteralPath $exe) {
    $sumsLines = @()
    foreach ($artifact in @($exe, $portableZip)) {
        $name = Split-Path -Leaf $artifact
        $sha = (Get-FileHash -LiteralPath $artifact -Algorithm SHA256).Hash.ToLowerInvariant()
        $mb = [math]::Round((Get-Item -LiteralPath $artifact).Length / 1MB, 2)
        $sumsLines += "$sha  $name"
        Write-Host "DONE: $artifact ($mb MB) [$sha]" -ForegroundColor Green
    }
    $sumsPath = Join-Path $outputDir 'SHA256SUMS.txt'
    [System.IO.File]::WriteAllText($sumsPath, (($sumsLines -join "`n") + "`n"), [System.Text.UTF8Encoding]::new($false))
    Write-Host "SHA256SUMS: $sumsPath" -ForegroundColor Green
} else {
    throw "Expected output not found: $exe"
}
